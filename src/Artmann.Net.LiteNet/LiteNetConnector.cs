using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // A client's UDP link to the host. Owns its NetManager and polls it whenever the inbox
    // runs dry, so ClientSession.Update drives it. Messages sent before the connection is up
    // wait and go out once it is.
    public class LiteNetConnector : LiteNetEvents, ITransport, INetStats, IFrameSender
    {
        private readonly NetManager _manager;
        private readonly ChannelStripes _stripes;
        private readonly List<byte[]> _waiting = new();
        private NetPeer _peer;
        private bool _connected;
        private bool _closed;
        private readonly string _key;

        // The key must be the listener's. limits: null keeps the defaults.
        public LiteNetConnector(string key, NetLimits limits = null)
        {
            limits ??= new NetLimits();
            _key = key;
            _stripes = new ChannelStripes(limits.maxHostMessageBytes);
            _manager = new NetManager(this)
            {
                EnableStatistics = true,
                DisconnectTimeout = limits.disconnectTimeoutMs,
                ChannelsCount = ChannelStripes.Channels,
            };
        }

        public bool IsConnected => !_closed;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        // The socket threads run until Close.
        public bool IsRunning => _manager.IsRunning;

        public string Address { get; private set; } = "";

        public long BytesSent => _manager.Statistics.BytesSent;

        public long BytesReceived => _manager.Statistics.BytesReceived;

        public int RoundTripMs => _peer?.RoundTripTime ?? 0;

        public void Connect(string host, int port)
        {
            Address = host;
            // A link to this machine stays on loopback, so the firewall isn't asked about it.
            if (IsLocal(host))
            {
                _manager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0);
            }
            else
            {
                _manager.Start();
            }

            _peer = _manager.Connect(host, port, _key);
        }

        private static bool IsLocal(string host)
        {
            if (string.Equals(host, "localhost", System.StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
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

        public void Flush()
        {
            if (!_closed && _manager.IsRunning)
            {
                _manager.TriggerUpdate();
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            if (_stripes.Count == 0 && !_closed)
            {
                _manager.PollEvents();
            }

            return _stripes.TryTake(out message);
        }

        // Also after the host dropped the link: its threads still run until stopped.
        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            _closed = true;
            if (_manager.IsRunning)
            {
                _manager.Stop();
            }
        }

        public override void OnPeerConnected(NetPeer peer)
        {
            _connected = true;
            foreach (var message in _waiting)
            {
                _stripes.Send(message, this);
            }

            _waiting.Clear();
        }

        public override void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (info.Reason == DisconnectReason.RemoteConnectionClose
                && info.AdditionalData?.AvailableBytes == 1
                && info.AdditionalData.TryGetByte(out var reason))
            {
                RemoteCloseReason = (NetDisconnectReason)reason;
            }
            _closed = true;
        }

        public override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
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

        public override void OnConnectionRequest(ConnectionRequest request)
        {
            request.Reject();
        }
    }
}
