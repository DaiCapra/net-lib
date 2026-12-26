namespace Artmann.Net.Replication
{
    // Reads what Wire writes. Past the end, or on a bad number, it fails for good and reads zeros.
    internal ref struct WireReader
    {
        private readonly ReadOnlySpan<byte> _bytes;

        public WireReader(ReadOnlySpan<byte> bytes)
        {
            _bytes = bytes;
        }

        public int Position { get; private set; }
        public bool Failed { get; private set; }

        public readonly bool IsAtEnd => Position == _bytes.Length;

        public ulong ReadVarint()
        {
            var value = 0UL;
            for (var shift = 0; shift < 64 && !IsAtEnd; shift += 7)
            {
                var next = _bytes[Position++];
                value |= (ulong)(next & 0x7F) << shift;
                if (next < 0x80)
                {
                    return Failed ? 0 : value;
                }
            }

            Failed = true;
            return 0;
        }

        // Fails, with null, on an index that names doesn't have.
        public string ReadName(NameTable names)
        {
            if (!names.TryGet(ReadVarint(), out var name))
            {
                Failed = true;
            }

            return name;
        }

        public ReadOnlySpan<byte> ReadBlock() => ReadBytes(ReadVarint());

        public ReadOnlySpan<byte> ReadBytes(ulong length)
        {
            if (Failed || length > (ulong)(_bytes.Length - Position))
            {
                Failed = true;
                return default;
            }

            var bytes = _bytes.Slice(Position, (int)length);
            Position += (int)length;
            return bytes;
        }
    }
}
