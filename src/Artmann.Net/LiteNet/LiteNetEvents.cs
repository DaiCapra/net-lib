using System.Net;
using System.Net.Sockets;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // Default LiteNetLib event callbacks. Subclasses override only what they use.
    public abstract class LiteNetEvents : INetEventListener
    {
        public virtual void OnConnectionRequest(ConnectionRequest request)
        {
            request.Reject();
        }

        public virtual void OnPeerConnected(NetPeer peer)
        {
        }

        public virtual void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
        }

        public virtual void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            reader.Recycle();
        }

        public virtual void OnNetworkError(IPEndPoint endPoint, SocketError error)
        {
        }

        public virtual void OnNetworkReceiveUnconnected(IPEndPoint endPoint, NetPacketReader reader, UnconnectedMessageType type)
        {
            reader.Recycle();
        }

        public virtual void OnNetworkLatencyUpdate(NetPeer peer, int latency)
        {
        }

        public virtual void OnMessageDelivered(NetPeer peer, object userData)
        {
        }

        public virtual void OnPeerAddressChanged(NetPeer peer, IPEndPoint previousAddress)
        {
        }
    }
}
