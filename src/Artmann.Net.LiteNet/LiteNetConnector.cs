using System.Diagnostics.CodeAnalysis;
using System.Net;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // A client's UDP link to the host. Owns its NetManager and polls it whenever the inbox
    // runs dry, so ClientSession.Update drives it. Messages sent before the connection is up
    // wait and go out once it is.
    public class LiteNetConnector : LiteNetSocket, ITransport, IFrameSender
    {
        private readonly string _key;
        private readonly ChannelStripes _stripes;
        private readonly List<byte[]> _waiting = new();
        private NetPeer _peer;
        private bool _connected;
        private bool _closed;

        // The key must be the listener's. limits: null keeps the defaults.
        public LiteNetConnector(string key, NetLimits limits = null)
            : base(limits ??= new NetLimits())
        {
            _key = key;
            _stripes = new ChannelStripes(limits.maxHostMessageBytes);
        }

        public bool IsConnected => !_closed;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        // The socket threads run until Close.
        public bool IsRunning => manager.IsRunning;

        public string Address { get; private set; } = "";

        public override int RoundTripMs => _peer?.RoundTripTime ?? 0;

        // False when no socket could be opened; the link is closed then.
        public bool Connect(string host, int port)
        {
            Address = host;
            // A link to this machine stays on loopback, so the firewall isn't asked about it.
            if (!Open(0, localOnly: IsLocal(host)))
            {
                Close();
                return false;
            }

            _peer = manager.Connect(host, port, _key);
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

            // Stop tells the host too, but can't carry a reason.
            if (reason != NetDisconnectReason.Unknown)
            {
                _peer?.Disconnect(new[] { (byte)reason });
            }

            manager.Stop();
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
            RemoteCloseReason = ReasonOf(info);
            _closed = true;
        }

        protected override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            var ok = _stripes.Receive(channel, reader.RawData, reader.Position, reader.AvailableBytes);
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
