using System.Diagnostics.CodeAnalysis;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // The host's link to one client over LiteNetLib. LiteNetListener fills the inbox while
    // it polls; messages go over ChannelStripes.
    public class LiteNetPeerTransport : ITransport, IFrameSender
    {
        private readonly NetPeer _peer;
        private readonly ChannelStripes _stripes;
        private bool _disconnected;

        public LiteNetPeerTransport(NetPeer peer, int maxMessageBytes)
        {
            _peer = peer;
            _stripes = new ChannelStripes(maxMessageBytes);
        }

        public bool IsConnected => !_disconnected;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        public string Address => _peer.Address.ToString();

        internal int RoundTripMs => _peer.RoundTripTime;

        public void Send(byte[] message)
        {
            if (!_disconnected)
            {
                _stripes.Send(message, this);
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            return _stripes.TryTake(out message);
        }

        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            if (_disconnected)
            {
                return;
            }

            _disconnected = true;
            if (reason == NetDisconnectReason.Unknown)
            {
                _peer.Disconnect();
            }
            else
            {
                _peer.Disconnect(new[] { (byte)reason });
            }
        }

        public void SendFrame(byte channel, byte[] frame, int length)
        {
            _peer.Send(frame, 0, length, channel, DeliveryMethod.ReliableOrdered);
        }

        // Frames that make no sense close the link.
        internal void Receive(byte channel, byte[] data, int offset, int length)
        {
            if (!_disconnected && !_stripes.Receive(channel, data, offset, length))
            {
                Close();
            }
        }

        // The far end's reason counts only if it closed first.
        internal void MarkDisconnected(NetDisconnectReason reason)
        {
            if (_disconnected)
            {
                return;
            }

            _disconnected = true;
            RemoteCloseReason = reason;
        }
    }
}
