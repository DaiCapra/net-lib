namespace Artmann.Net.Replication
{
    // Items in the order of the version they happened at, kept until every reader has passed them.
    internal class VersionedLog<T>
    {
        private readonly List<(T item, ulong version)> _entries = new();

        public int Count => _entries.Count;

        public (T item, ulong version) this[int index] => _entries[index];

        public void Add(T item, ulong version)
        {
            _entries.Add((item, version));
        }

        // The index of the first entry newer than version. From the end: readers are seldom far behind.
        public int After(ulong version)
        {
            var index = _entries.Count;
            while (index > 0 && _entries[index - 1].version > version)
            {
                index--;
            }

            return index;
        }

        // Keeps the entries newer than oldest.
        public void Prune(ulong oldest)
        {
            _entries.RemoveRange(0, After(oldest));
        }
    }
}
