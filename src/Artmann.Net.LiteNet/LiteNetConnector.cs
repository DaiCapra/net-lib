using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // A client's UDP link to the host. Owns its NetManager and polls it whenever the inbox
    // runs dry, so ClientSession.Update drives it. Messages sent before the connection is up
    // wait and go out once it is. It connects once: the next connection takes a new connector.
    public class LiteNetConnector : LiteNetSocket, ITransport, IFrameSender
    {
        private readonly string _key;
        private readonly ChannelStripes _stripes;
        private readonly List<byte[]> _waiting = new();

        // The host's addresses not tried yet.
        private readonly Queue<IPAddress> _untried = new();
        private int _port;

        // Finds them, off the game's thread. Null when it is done, or there was nothing to look up.
        private Task<List<IPAddress>> _lookup;
        private NetPeer _peer;
        private bool _isUsed;
        private bool _connected;
        private bool _closed;
        private bool _isStopping;

        // The key must be the listener's. limits: null keeps the defaults. extraMessageBytes: see LiteNetListener.
        public LiteNetConnector(string key, NetLimits limits = null, int extraMessageBytes = 0)
            : base(limits ??= new NetLimits())
        {
            _key = key;
            _stripes = new ChannelStripes(MessageLimit(limits.maxHostMessageBytes, extraMessageBytes), limits.maxSnapshotBytes);
        }

        public bool IsConnected => !_closed;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        // The socket threads run until Close, and then until the host has heard of it (CloseWaitMs).
        public bool IsRunning => manager.IsRunning;

        public string Address { get; private set; } = "";

        public override int RoundTripMs => _peer?.RoundTripTime ?? 0;

        // False when no socket could be opened, or the port or the address can't be one; the link is closed then. A
        // host name is looked up off the game's thread, and TryReceive goes on once it is found. One that nobody knows
        // closes the link then.
        public bool Connect(string host, int port)
        {
            if (_isUsed || _closed)
            {
                throw new InvalidOperationException("This connector was used or closed already. Make a new one for each connection.");
            }

            _isUsed = true;
            Address = host;
            _port = port;

            // A link to this machine stays on loopback, so the firewall isn't asked about it.
            var isStarted = port is >= IPEndPoint.MinPort and <= IPEndPoint.MaxPort && Open(0, localOnly: IsLocal(host));
            if (isStarted && !IsAddress(host))
            {
                _lookup = Task.Run(() => Find(host));
                return true;
            }

            if (!isStarted || !TryFirst(Find(host)))
            {
                Close();
                return false;
            }

            return true;
        }

        // The addresses to try, in order: a host can have an IPv6 one that this machine can't reach. A host name's are
        // asked for off the game's thread.
        protected virtual IEnumerable<IPAddress> Resolve(string host)
        {
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return new[] { IPAddress.Loopback };
            }

            var all = Dns.GetHostAddresses(host);
            var six = all.Where(address => address.AddressFamily == AddressFamily.InterNetworkV6 && Socket.OSSupportsIPv6).Take(1);
            var four = all.Where(address => address.AddressFamily == AddressFamily.InterNetwork).Take(1);
            return six.Concat(four);
        }

        // None for a host name nobody knows.
        private List<IPAddress> Find(string host)
        {
            try
            {
                return Resolve(host).ToList();
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException)
            {
                return new List<IPAddress>();
            }
        }

        private bool TryFirst(List<IPAddress> addresses)
        {
            foreach (var address in addresses)
            {
                _untried.Enqueue(address);
            }

            return TryNext();
        }

        private bool TryNext()
        {
            if (!_untried.TryDequeue(out var address))
            {
                return false;
            }

            _peer = manager.Connect(new IPEndPoint(address, _port), _key);
            return true;
        }

        // Needs no lookup.
        private static bool IsAddress(string host)
        {
            return IsLocal(host) || IPAddress.TryParse(host, out _);
        }

        private static bool IsLocal(string host)
        {
            return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
        }

        public void Send(byte[] message)
        {
            if (_closed)
            {
                return;
            }

            if (_connected)
            {
                _stripes.Send(message, this);
            }
            else
            {
                _waiting.Add(message);
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            if (_stripes.TryTake(out message))
            {
                return true;
            }

            if (!_closed && _lookup is { IsCompleted: true })
            {
                EndLookup();
            }

            if (!_closed)
            {
                manager.PollEvents();
            }

            return _stripes.TryTake(out message);
        }

        private void EndLookup()
        {
            var addresses = _lookup.GetAwaiter().GetResult();
            _lookup = null;
            if (!TryFirst(addresses))
            {
                Close();
            }
        }

        // Also after the host dropped the link: its threads still run until stopped. A
        // lookup that isn't done is left to end by itself, and nobody takes what it finds.
        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            _closed = true;
            if (_isStopping)
            {
                return;
            }

            _isStopping = true;
            if (_peer == null || _peer.ConnectionState == ConnectionState.Disconnected)
            {
                manager.Stop();
                return;
            }

            _peer.Disconnect(reason == NetDisconnectReason.Unknown ? Array.Empty<byte>() : new[] { (byte)reason });
            _ = StopOnceHeard(_peer);
        }

        // The packet that tells the host can get lost, so the socket stays to say it again. Off the game's thread.
        private Task StopOnceHeard(NetPeer peer)
        {
            return Task.Run(async () =>
            {
                var until = Environment.TickCount64 + CloseWaitMs;
                while (peer.ConnectionState != ConnectionState.Disconnected && Environment.TickCount64 < until)
                {
                    await Task.Delay(CloseCheckMs);
                }

                manager.Stop();
            });
        }

        protected override void OnPeerConnected(NetPeer peer)
        {
            _connected = true;
            foreach (var message in _waiting)
            {
                _stripes.Send(message, this);
            }

            _waiting.Clear();
        }

        protected override void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            var isUnanswered = !_connected && !_closed && info.Reason == DisconnectReason.ConnectionFailed;
            if (isUnanswered && TryNext())
            {
                return;
            }

            RemoteCloseReason = ReasonOf(info);
            _closed = true;
        }

        protected override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            // The poll that read a bad frame goes on with what came behind it.
            var ok = _closed || _stripes.Receive(channel, reader.RawData, reader.Position, reader.AvailableBytes);
            reader.Recycle();
            if (!ok)
            {
                Close();
            }
        }

        public void SendFrame(byte channel, byte[] frame, int length)
        {
            _peer.Send(frame, 0, length, channel, DeliveryMethod.ReliableOrdered);
        }

        protected override void OnConnectionRequest(ConnectionRequest request)
        {
            request.Reject();
        }
    }
}
