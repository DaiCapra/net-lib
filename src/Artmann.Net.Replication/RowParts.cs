namespace Artmann.Net.Replication
{
    // The parts of one row in an update. Valid only during the call it is given to.
    public readonly ref struct RowParts
    {
        private readonly ReadOnlySpan<byte> _row;
        private readonly List<Part> _parts;

        internal RowParts(ReadOnlySpan<byte> row, List<Part> parts, List<string> gone, bool isWhole)
        {
            _row = row;
            _parts = parts;
            Gone = gone;
            IsWhole = isWhole;
        }

        public bool IsWhole { get; }

        // Names of the parts the row no longer has.
        public IReadOnlyList<string> Gone { get; }

        public int Count => _parts.Count;

        public string Name(int index) => _parts[index].name;

        public ReadOnlySpan<byte> Bytes(int index) => _row.Slice(_parts[index].start, _parts[index].length);

        internal struct Part
        {
            public string name;
            public int start;
            public int length;
        }
    }
}
