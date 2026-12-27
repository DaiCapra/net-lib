using System.Net;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // What the listener and the connector share: one LiteNetLib socket, its settings and its counters.
    // Events arrive only inside PollEvents, on the caller's thread.
    public abstract class LiteNetSocket : INetStats
    {
        // What one packet carries of a frame, at the smallest MTU.
        internal static readonly int PacketBytes = NetConstants.InitialMtu - NetConstants.FragmentedHeaderTotalSize;

        // How long the socket stays open after a close, at most, for the far end to hear of it. LiteNetLib says it
        // again every 300 ms.
        protected const int CloseWaitMs = 1000;

        // How often whoever waits for that looks.
        protected const int CloseCheckMs = 10;

        protected readonly NetManager manager;

        protected LiteNetSocket(NetLimits limits)
        {
            var events = new EventBasedNetListener();
            events.ConnectionRequestEvent += OnConnectionRequest;
            events.PeerConnectedEvent += OnPeerConnected;
            events.PeerDisconnectedEvent += OnPeerDisconnected;
            events.NetworkReceiveEvent += OnNetworkReceive;
            manager = new NetManager(events)
            {
                EnableStatistics = true,
                DisconnectTimeout = limits.disconnectTimeoutMs,
                ChannelsCount = ChannelStripes.Channels,

                // One frame's worth: the far end picks the number, and LiteNetLib makes room for it before the packets come.
                MaxFragmentsCount = (ushort)((ChannelStripes.FrameBytes + PacketBytes - 1) / PacketBytes),
            };
        }

        public long BytesSent => manager.Statistics.BytesSent;

        public long BytesReceived => manager.Statistics.BytesReceived;

        public abstract int RoundTripMs { get; }

        // The reason in the far end's Close: one byte with its disconnect. Unknown when it sent none, or one this build doesn't know.
        protected static NetDisconnectReason ReasonOf(DisconnectInfo info)
        {
            if (info.Reason != DisconnectReason.RemoteConnectionClose || info.AdditionalData is not { AvailableBytes: 1 } data)
            {
                return NetDisconnectReason.Unknown;
            }

            var reason = (NetDisconnectReason)data.GetByte();
            return Enum.IsDefined(reason) ? reason : NetDisconnectReason.Unknown;
        }

        // The largest message to take. A limit of int.MaxValue stands for none, so the sum may not wrap.
        protected static int MessageLimit(int maxBytes, int extraBytes)
        {
            return (int)Math.Min((long)maxBytes + extraBytes, int.MaxValue);
        }

        // Queued sends go out now, not at the manager's next update.
        public void Flush()
        {
            manager.TriggerUpdate();
        }

        // Local only binds the loopback addresses, so Windows doesn't ask to let it through the firewall.
        protected virtual bool Open(int port, bool localOnly)
        {
            return localOnly
                ? manager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, port)
                : manager.Start(port);
        }

        protected abstract void OnConnectionRequest(ConnectionRequest request);

        protected abstract void OnPeerConnected(NetPeer peer);

        protected abstract void OnPeerDisconnected(NetPeer peer, DisconnectInfo info);

        protected abstract void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method);
    }
}
