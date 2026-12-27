using System.Buffers;

namespace Artmann.Net.Replication
{
    // A ComparedTable over a map of items with ids, each item one part. The client's map is changed
    // before a callback runs.
    public class MapTable<T> : IRows
    {
        private const string PartName = "";

        // Asked every time, since a load can bring another map.
        private readonly Func<IDictionary<ulong, T>> _items;
        private readonly Action<T, IBufferWriter<byte>> _write;
        private readonly Func<ReadOnlySpan<byte>, T> _read;
        private readonly Func<T, ulong> _hash;

        internal MapTable(Func<IDictionary<ulong, T>> items, Action<T, IBufferWriter<byte>> write, Func<ReadOnlySpan<byte>, T> read, Func<T, ulong> hash)
        {
            _items = items;
            _write = write;
            _read = read;
            _hash = hash;
        }

        internal ComparedTable Table { get; set; }

        // Host: see IRows.Found.
        public Action<ulong, T> Found { get; set; }

        // Client.
        public Action<ulong, T> Added { get; set; }

        // Client: the old item, then the new one. An item that was removed and another added under its id
        // is told as Removed and Added if a scan came between, else as Changed: the host saw only that the
        // item is another.
        public Action<ulong, T, T> Changed { get; set; }

        // Client.
        public Action<ulong, T> Removed { get; set; }

        // Client: after the items and removals of one update.
        public Action Applied { get; set; }

        public int LastScanRows => Table.LastScanRows;

        public bool ComparesAll => Table.ComparesAll;

        public void Touch(ulong id) => Table.Touch(id);

        public void Signal() => Table.Signal();

        int IRows.Count => _items().Count;

        bool IRows.Has(ulong id) => _items().ContainsKey(id);

        void IRows.List(List<ulong> ids) => ids.AddRange(_items().Keys);

        void IRows.Write(ulong id, PartWriter parts)
        {
            var item = _items()[id];
            if (_hash == null)
            {
                _write(item, parts.Begin(PartName));
            }
            else if (parts.Begin(PartName, _hash(item), out var into))
            {
                _write(item, into);
            }
        }

        void IRows.Found(ulong id) => Found?.Invoke(id, _items()[id]);

        void IRows.Added(ulong id, RowParts parts)
        {
            var item = _read(parts.Bytes(0));
            _items()[id] = item;
            Added?.Invoke(id, item);
        }

        void IRows.Changed(ulong id, RowParts parts)
        {
            var item = _read(parts.Bytes(0));
            var items = _items();
            var old = items[id];
            if (parts.IsWhole)
            {
                items.Remove(id);
                try
                {
                    Removed?.Invoke(id, old);
                }
                finally
                {
                    // Also when it threw: the host has the new item, and won't send it again.
                    items[id] = item;
                }

                Added?.Invoke(id, item);
                return;
            }

            items[id] = item;
            Changed?.Invoke(id, old, item);
        }

        void IRows.Removed(ulong id)
        {
            _items().Remove(id, out var old);
            Removed?.Invoke(id, old);
        }

        void IRows.Applied() => Applied?.Invoke();
    }
}
