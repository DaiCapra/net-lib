namespace Artmann.Net
{
    // Takes a snapshot apart to send, and puts its parts back together.
    public class PartAssembly
    {
        public const int MaxBytes = 512 * 1024 * 1024;

        private readonly int _maxBytes;
        private int _parts;

        public PartAssembly(int maxBytes = MaxBytes)
        {
            _maxBytes = maxBytes;
        }

        public byte[] Bytes { get; private set; }
        public int Received { get; private set; }
        public int Total { get; private set; }
        public bool IsComplete { get; private set; }

        // At least one part, also of an empty snapshot.
        public static IEnumerable<SnapshotPartMessage> Split(byte[] snapshot, int partBytes)
        {
            var count = Math.Max(1, (int)(((long)snapshot.Length + partBytes - 1) / partBytes));
            for (var index = 0; index < count; index++)
            {
                var start = index * partBytes;
                var end = start + Math.Min(partBytes, snapshot.Length - start);
                yield return new SnapshotPartMessage { index = index, count = count, totalBytes = snapshot.Length, bytes = snapshot[start..end] };
            }
        }

        // False when the part is invalid; the assembly is cleared then.
        public bool Add(SnapshotPartMessage part)
        {
            if (!IsValidPart(part))
            {
                Clear();
                return false;
            }

            if (part.index == 0)
            {
                Clear();
                Bytes = new byte[part.totalBytes];
                Total = part.totalBytes;
            }

            Buffer.BlockCopy(part.bytes, 0, Bytes, Received, part.bytes.Length);
            Received += part.bytes.Length;
            _parts++;
            IsComplete = _parts == part.count && Received == Total;
            return true;
        }

        public void Clear()
        {
            Bytes = null;
            Received = 0;
            Total = 0;
            IsComplete = false;
            _parts = 0;
        }

        private bool IsValidPart(SnapshotPartMessage part)
        {
            if (part == null || part.bytes == null || part.count <= 0)
            {
                return false;
            }

            if (part.index == 0)
            {
                return part.totalBytes <= _maxBytes && part.bytes.Length <= part.totalBytes;
            }

            var isInOrder = Bytes != null && !IsComplete && part.index == _parts;
            return isInOrder && (long)Received + part.bytes.Length <= Total;
        }
    }
}
