namespace Artmann.Net
{
    public enum SplitResult
    {
        // Part of a larger message; more frames follow.
        Partial,

        // A whole message is ready.
        Message,

        // Not something this splitter wrote, or out of order. The link should be closed.
        Invalid,
    }

    // For a link with a message size limit (Steam: 512 KB). Writes a message as frames under
    // the limit and puts them back together on the other end. Frames arrive in order, since
    // the link is reliable and ordered. The receiving side's message limit depends on who
    // sends (NetLimits.maxClientMessageBytes or maxHostMessageBytes), so there's no default.
    //
    // Frame: kind 0 is a whole message, the rest is the message. Kind 1 is one part: index
    // and count as two bytes each, then that part's bytes.
    public class MessageSplitter
    {
        public const int DefaultLimit = 256 * 1024;

        private const byte WholeKind = 0;
        private const byte PartKind = 1;
        private const int WholeHeader = 1;
        private const int PartHeader = 5;

        // A bigger assembly buffer (a world download) is let go once its message is out.
        private const int KeptAssemblyBytes = 1024 * 1024;

        private readonly int _maxMessageBytes;
        private byte[] _assembly = Array.Empty<byte>();
        private int _count;
        private int _parts;
        private int _received;

        public MessageSplitter(int limit, int maxMessageBytes)
        {
            if (limit <= PartHeader)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }

            Limit = limit;

            // int.MaxValue stands for no limit, and is a little longer than an array can be.
            _maxMessageBytes = Math.Min(maxMessageBytes, Array.MaxLength);
        }

        // The longest frame; WriteFrame needs a buffer this long.
        public int Limit { get; }

        public int FrameCount(int messageLength)
        {
            if (messageLength <= Limit - WholeHeader)
            {
                return 1;
            }

            var partBytes = Limit - PartHeader;
            var count = (int)(((long)messageLength + partBytes - 1) / partBytes);
            if (count > ushort.MaxValue)
            {
                throw new InvalidOperationException($"A message of {messageLength} bytes is too large to split.");
            }

            return count;
        }

        // Writes frame `index` of the message into `frame` and returns its length. Reuse one
        // buffer for every frame: the link copies it when sending.
        public int WriteFrame(byte[] message, int index, byte[] frame)
        {
            var count = FrameCount(message.Length);
            if (count == 1)
            {
                frame[0] = WholeKind;
                Buffer.BlockCopy(message, 0, frame, WholeHeader, message.Length);
                return message.Length + WholeHeader;
            }

            var partBytes = Limit - PartHeader;
            var offset = index * partBytes;
            var length = Math.Min(partBytes, message.Length - offset);
            frame[0] = PartKind;
            frame[1] = (byte)index;
            frame[2] = (byte)(index >> 8);
            frame[3] = (byte)count;
            frame[4] = (byte)(count >> 8);
            Buffer.BlockCopy(message, offset, frame, PartHeader, length);
            return length + PartHeader;
        }

        // Takes the first `length` bytes of `frame` (copied, so the buffer can be reused).
        // `message` is set when the result is Message.
        public SplitResult Join(byte[] frame, int length, out byte[] message)
        {
            return Join(frame, 0, length, out message);
        }

        // The frame starts at `offset`, so a reader's buffer can be used as it is.
        public SplitResult Join(byte[] frame, int offset, int length, out byte[] message)
        {
            message = null;
            if (length <= 0)
            {
                return Fail();
            }

            if (frame[offset] == WholeKind)
            {
                return JoinWhole(frame, offset, length, out message);
            }

            if (frame[offset] == PartKind)
            {
                return JoinPart(frame, offset, length, out message);
            }

            return Fail();
        }

        private SplitResult JoinWhole(byte[] frame, int offset, int length, out byte[] message)
        {
            message = null;
            var isMidMessage = _parts > 0;
            if (isMidMessage || length - WholeHeader > _maxMessageBytes)
            {
                return Fail();
            }

            message = new byte[length - WholeHeader];
            Buffer.BlockCopy(frame, offset + WholeHeader, message, 0, message.Length);
            return SplitResult.Message;
        }

        private SplitResult JoinPart(byte[] frame, int offset, int length, out byte[] message)
        {
            message = null;
            if (length < PartHeader)
            {
                return Fail();
            }

            var index = frame[offset + 1] | (frame[offset + 2] << 8);
            var count = frame[offset + 3] | (frame[offset + 4] << 8);
            var isFirst = _parts == 0;
            var isExpected = index == _parts && index < count && count >= 2 && (isFirst || count == _count);
            var partLength = length - PartHeader;
            if (!isExpected || (long)_received + partLength > _maxMessageBytes)
            {
                return Fail();
            }

            Append(frame, offset + PartHeader, partLength);
            _count = count;
            _parts++;

            if (index < count - 1)
            {
                return SplitResult.Partial;
            }

            message = new byte[_received];
            Buffer.BlockCopy(_assembly, 0, message, 0, _received);
            Reset();
            return SplitResult.Message;
        }

        // Straight into one growing buffer, so a large message is copied once on the way in.
        private void Append(byte[] frame, int start, int partLength)
        {
            var needed = _received + partLength;
            if (needed > _assembly.Length)
            {
                var grown = Math.Min(_maxMessageBytes, Math.Max(needed, _assembly.Length * 2L));
                Array.Resize(ref _assembly, (int)grown);
            }

            Buffer.BlockCopy(frame, start, _assembly, _received, partLength);
            _received = needed;
        }

        private SplitResult Fail()
        {
            Reset();
            return SplitResult.Invalid;
        }

        private void Reset()
        {
            _count = 0;
            _parts = 0;
            _received = 0;
            if (_assembly.Length > KeptAssemblyBytes)
            {
                _assembly = Array.Empty<byte>();
            }
        }
    }
}
