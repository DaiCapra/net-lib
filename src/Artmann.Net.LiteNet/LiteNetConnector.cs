using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // A client's UDP link to the host. Owns its NetManager and polls it whenever the inbox
    // runs dry, so ClientSession.Update drives it. Messages sent before the connection is up
    // wait and go out once it is.
    public class LiteNetConnector : LiteNetSocket, ITransport, IFrameSender
    {
        // How long the socket stays open after Close, at most, for the host to hear of it. LiteNetLib says it again
        // every 300 ms.
        private const int CloseWaitMs = 1000;

        private readonly string _key;
        private readonly ChannelStripes _stripes;
        private readonly List<byte[]> _waiting = new();

        // The host's addresses not tried yet.
        private readonly Queue<IPEndPoint> _untried = new();
        private NetPeer _peer;
        private bool _connected;
        private bool _closed;
        private bool _isStopping;

        // The key must be the listener's. limits: null keeps the defaults. extraMessageBytes: see LiteNetListener.
        public LiteNetConnector(string key, NetLimits limits = null, int extraMessageBytes = 0)
            : base(limits ??= new NetLimits())
        {
            _key = key;
            _stripes = new ChannelStripes(limits.maxHostMessageBytes + extraMessageBytes, limits.maxSnapshotBytes);
        }

        public bool IsConnected => !_closed;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        // The socket threads run until Close, and then until the host has heard of it (CloseWaitMs).
        public bool IsRunning => manager.IsRunning;

        public string Address { get; private set; } = "";

        public override int RoundTripMs => _peer?.RoundTripTime ?? 0;

        // False when no socket could be opened, or the host has no address; the link is closed then.
        public bool Connect(string host, int port)
        {
            Address = host;
            // A link to this machine stays on loopback, so the firewall isn't asked about it.
            if (!Open(0, localOnly: IsLocal(host)) || !Find(host, port) || !TryNext())
            {
                Close();
                return false;
            }

            return true;
        }

        // The addresses to try, in order: a host can have an IPv6 one that this machine can't reach.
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

        // False for a host name nobody knows, or a port that can't be one.
        private bool Find(string host, int port)
        {
            try
            {
                foreach (var address in Resolve(host))
                {
                    _untried.Enqueue(new IPEndPoint(address, port));
                }

                return true;
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException)
            {
                return false;
            }
        }

        private bool TryNext()
        {
            if (!_untried.TryDequeue(out var target))
            {
                return false;
            }

            _peer = manager.Connect(target, _key);
            return true;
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

            if (!_closed)
            {
                manager.PollEvents();
            }

            return _stripes.TryTake(out message);
        }

        // Also after the host dropped the link: its threads still run until stopped.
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
                    await Task.Delay(10);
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
