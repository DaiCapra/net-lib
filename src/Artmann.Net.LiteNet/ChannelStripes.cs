using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net.LiteNet
{
    public interface IFrameSender
    {
        // Sends the first `length` bytes reliably and in order on that channel. The buffer is reused.
        void SendFrame(byte channel, byte[] frame, int length);
    }

    // One LiteNetLib reliable channel moves about 2 MB/s, even on localhost (its send window is
    // 64 packets). Messages are cut into frames (MessageSplitter) and the frames go round the
    // channels in turn, so a world download uses all their windows at once. The other end reads
    // the channels in the same turn, so messages come out whole and in the order they were sent.
    public class ChannelStripes
    {
        public const int Channels = 16;

        // Small enough that a large message covers every channel.
        public const int FrameBytes = 64 * 1024;

        // Frames ahead of the channel being read may always take this much: they can belong to many small messages,
        // and one lost packet holds them all up.
        public const int MinEarlyBytes = 4 * Channels * FrameBytes;

        // What holding a frame costs on top of its bytes, so many tiny ones count for what they take.
        private const int EarlyFrameCost = 64;

        private readonly MessageSplitter _sendSplitter;
        private readonly MessageSplitter _receiveSplitter;
        private readonly byte[] _frame = new byte[FrameBytes];
        private readonly Queue<byte[]>[] _early = new Queue<byte[]>[Channels];
        private readonly Queue<byte[]> _messages = new();
        private readonly int _maxEarlyBytes;
        private long _earlyBytes;
        private int _sendChannel;
        private int _receiveChannel;

        // maxEarlyBytes: how much may arrive ahead of the channel being read. Never less than one message or MinEarlyBytes.
        public ChannelStripes(int maxReceiveBytes, int maxEarlyBytes = MinEarlyBytes)
        {
            _sendSplitter = new MessageSplitter(FrameBytes, int.MaxValue);
            _receiveSplitter = new MessageSplitter(FrameBytes, maxReceiveBytes);
            _maxEarlyBytes = Math.Max(maxReceiveBytes, Math.Max(maxEarlyBytes, MinEarlyBytes));
            for (var i = 0; i < Channels; i++)
            {
                _early[i] = new Queue<byte[]>();
            }
        }

        public void Send(byte[] message, IFrameSender sender)
        {
            var count = _sendSplitter.FrameCount(message.Length);
            for (var i = 0; i < count; i++)
            {
                var length = _sendSplitter.WriteFrame(message, i, _frame);
                sender.SendFrame((byte)_sendChannel, _frame, length);
                _sendChannel = (_sendChannel + 1) % Channels;
            }
        }

        // False when the frames make no sense; close the link then.
        public bool Receive(byte channel, byte[] data, int offset, int length)
        {
            if (channel >= Channels || length <= 0)
            {
                return false;
            }

            if (channel != _receiveChannel)
            {
                // A far end that never fills the channel being read can't make this hold everything.
                _earlyBytes += length + EarlyFrameCost;
                if (_earlyBytes > _maxEarlyBytes)
                {
                    return false;
                }

                _early[channel].Enqueue(data.AsSpan(offset, length).ToArray());
                return true;
            }

            if (!Join(data, offset, length))
            {
                return false;
            }

            // Frames that came ahead of this one.
            while (_early[_receiveChannel].TryDequeue(out var frame))
            {
                _earlyBytes -= frame.Length + EarlyFrameCost;
                if (!Join(frame, 0, frame.Length))
                {
                    return false;
                }
            }

            return true;
        }

        public bool TryTake([NotNullWhen(true)] out byte[]? message)
        {
            return _messages.TryDequeue(out message);
        }

        private bool Join(byte[] frame, int offset, int length)
        {
            var result = _receiveSplitter.Join(frame, offset, length, out var message);
            if (result == SplitResult.Invalid)
            {
                return false;
            }

            if (result == SplitResult.Message)
            {
                _messages.Enqueue(message);
            }

            _receiveChannel = (_receiveChannel + 1) % Channels;
            return true;
        }
    }
}
