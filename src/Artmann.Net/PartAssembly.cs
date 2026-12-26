using System;

namespace Artmann.Net
{
    // Puts a snapshot sent in parts back together: a join, or a handover.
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

        // False when the part is invalid; the assembly is cleared then.
        public bool Add(SnapshotPartMessage part)
        {
            var isValid = IsValidPart(part);
            if (!isValid)
            {
                Clear();
                return false;
            }

            if (part.index == 0)
            {
                Start(part.totalBytes);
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
                return IsValidTotal(part.totalBytes) && part.bytes.Length <= part.totalBytes;
            }

            var isInOrder = Bytes != null && !IsComplete && part.index == _parts;
            return isInOrder && Received + part.bytes.Length <= Total;
        }

        private bool IsValidTotal(int totalBytes)
        {
            return totalBytes >= 0 && totalBytes <= _maxBytes;
        }

        private void Start(int totalBytes)
        {
            Bytes = new byte[totalBytes];
            Total = totalBytes;
            Received = 0;
            IsComplete = false;
            _parts = 0;
        }
    }
}
