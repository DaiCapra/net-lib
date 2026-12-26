using System.Diagnostics.CodeAnalysis;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // The host's link to one client over LiteNetLib. LiteNetListener fills the inbox while
    // it polls; messages go over ChannelStripes.
    public class LiteNetPeerTransport : ITransport, IFrameSender
    {
        // The queue holds a whole world, sent at once, and this much more.
        private const int QueueRoomBytes = 64 * 1024 * 1024;

        private readonly NetPeer _peer;
        private readonly ChannelStripes _stripes;
        private readonly SendWatch _watch;
        private bool _disconnected;

        // maxWorldBytes: the largest world that may wait to be sent (NetLimits.maxSnapshotBytes).
        public LiteNetPeerTransport(NetPeer peer, int maxMessageBytes, int maxWorldBytes = PartAssembly.MaxBytes)
        {
            _watch = new SendWatch(((long)maxWorldBytes + QueueRoomBytes) / LiteNetSocket.PacketBytes);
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
                _watch.Look(QueuedPackets(), Environment.TickCount64);
                _stripes.Send(message, this);
                _watch.Sent(QueuedPackets());
            }
        }

        // Closes the link when the player has stopped taking what is sent: LiteNetLib would queue it without end.
        internal void CheckQueue()
        {
            if (!_disconnected && _watch.Look(QueuedPackets(), Environment.TickCount64))
            {
                Close();
            }
        }

        private long QueuedPackets()
        {
            var count = 0L;
            for (byte channel = 0; channel < ChannelStripes.Channels; channel++)
            {
                count += _peer.GetPacketsCountInReliableQueue(channel, ordered: true);
            }

            return count;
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
