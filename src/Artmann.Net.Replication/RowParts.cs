namespace Artmann.Net.Replication
{
    // The parts of one row in an update. Valid only during the call it is given to.
    public readonly ref struct RowParts
    {
        private readonly ReadOnlySpan<byte> _row;
        private readonly List<(string name, Range range)> _parts;

        internal RowParts(ReadOnlySpan<byte> row, List<(string name, Range range)> parts, List<string> gone, bool isWhole)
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

        public ReadOnlySpan<byte> Bytes(int index) => _row[_parts[index].range];
    }
}
