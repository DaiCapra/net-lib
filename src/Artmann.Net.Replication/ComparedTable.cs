using System.Buffers;

namespace Artmann.Net.Replication
{
    // Finds what changed by comparing each part of each row with what it last saw, and sends only the
    // changed parts. Touch, Signal and a sweep make that cheaper for a big table.
    public class ComparedTable : ITable
    {
        private readonly IRows _rows;
        private readonly NameTable _names;
        private readonly PartWriter _writer;

        // Scans it takes to compare every row: 1 is all of them each scan, 0 is never.
        private readonly int _sweep;

        private readonly Dictionary<ulong, RowStamp> _stamps = new();
        private readonly VersionedLog<ulong> _changes = new();

        // The known ids of each slice of the sweep (id % _sweep).
        private readonly HashSet<ulong>[] _slices;
        private int _slice;

        // The scan under way compares every row. Still set after one that threw, so the next does it over.
        private bool _isScanOfAll;

        // Goes up with every scan. The version doesn't: the scan after one that threw has the same again.
        private ulong _scans;

        private readonly List<ulong> _touched = new();
        private readonly HashSet<ulong> _touchedIds = new();

        private readonly List<ulong> _ids = new();
        private readonly List<(string name, Range range)> _parts = new();
        private readonly List<string> _goneParts = new();

        internal ComparedTable(string name, IRows rows, int sweep, NameTable names)
        {
            Name = name;
            _rows = rows;
            _sweep = sweep;
            _names = names;
            _writer = new PartWriter(names);
            _slices = new HashSet<ulong>[sweep > 1 ? sweep : 0];
            for (var i = 0; i < _slices.Length; i++)
            {
                _slices[i] = new HashSet<ulong>();
            }
        }

        public string Name { get; }

        // Rows the last scan compared: its cost.
        public int LastScanRows { get; private set; }

        // Host: the next scan compares every row anyway, so there is no need to look for rows to touch.
        // Always so without readers.
        public bool ComparesAll { get; private set; } = true;

        // Host: the next scan compares this row, which may be new or gone.
        public void Touch(ulong id)
        {
            if (!ComparesAll && _touchedIds.Add(id))
            {
                _touched.Add(id);
            }
        }

        // Host: the next scan compares every row.
        public void Signal()
        {
            ComparesAll = true;
        }

        void ITable.Scan(ulong version, bool all, List<ulong> removed)
        {
            LastScanRows = 0;
            _scans++;
            _writer.StartScan();
            _isScanOfAll |= ComparesAll || all;

            // Before the first compare: a signal or touch made during the scan is for the next one.
            ComparesAll = _sweep == 1;
            if (_isScanOfAll)
            {
                ClearTouched();
                CompareAll(version);
            }
            else
            {
                CompareTouched(version, removed);
                CompareSlice(version, removed);
            }

            CompareCounts(version, removed);
            _isScanOfAll = false;
        }

        private void CompareAll(ulong version)
        {
            _ids.Clear();
            _rows.List(_ids);
            foreach (var id in _ids)
            {
                Compare(id, version);
            }
        }

        // By index: a new row can touch others. One this scan has compared already waits for the next, so
        // rows that touch each other can't keep it going.
        private void CompareTouched(ulong version, List<ulong> removed)
        {
            var kept = 0;
            var i = 0;
            try
            {
                for (; i < _touched.Count; i++)
                {
                    var id = _touched[i];
                    if (_stamps.TryGetValue(id, out var row) && row.scanned == _scans)
                    {
                        _touched[kept++] = id;
                        continue;
                    }

                    _touchedIds.Remove(id);
                    CompareOrRemove(id, version, removed);
                }
            }
            finally
            {
                // The row that threw is still touched, and so are those after it. The ones before are done:
                // left in, they would pile up while every scan throws.
                if (i < _touched.Count)
                {
                    _touchedIds.Add(_touched[i]);
                }

                _touched.RemoveRange(kept, i - kept);
            }
        }

        private void CompareSlice(ulong version, List<ulong> removed)
        {
            if (_slices.Length == 0)
            {
                return;
            }

            _ids.Clear();
            _ids.AddRange(_slices[_slice]);
            foreach (var id in _ids)
            {
                CompareOrRemove(id, version, removed);
            }

            // Last: a scan that threw does the slice over.
            _slice = (_slice + 1) % _slices.Length;
        }

        // Rows that came or went without a touch. One of each at once is left to the sweep.
        private void CompareCounts(ulong version, List<ulong> removed)
        {
            if (_stamps.Count == _rows.Count)
            {
                return;
            }

            _ids.Clear();
            _ids.AddRange(_stamps.Keys);
            foreach (var id in _ids)
            {
                if (!_rows.Has(id))
                {
                    Forget(id, removed);
                }
            }

            if (_stamps.Count == _rows.Count)
            {
                return;
            }

            _ids.Clear();
            _rows.List(_ids);
            foreach (var id in _ids)
            {
                if (!_stamps.ContainsKey(id))
                {
                    Compare(id, version);
                }
            }
        }

        private void CompareOrRemove(ulong id, ulong version, List<ulong> removed)
        {
            if (_rows.Has(id))
            {
                Compare(id, version);
            }
            else
            {
                Forget(id, removed);
            }
        }

        private void Compare(ulong id, ulong version)
        {
            LastScanRows++;
            var isNew = !_stamps.TryGetValue(id, out var row);
            if (isNew)
            {
                row = new RowStamp();
            }

            _writer.StartCompare(row, version);
            _rows.Write(id, _writer);
            var isChanged = _writer.EndCompare();
            row.scanned = _scans;
            if (isNew || isChanged)
            {
                row.version = version;
                _changes.Add(id, version);
            }

            if (isNew)
            {
                AddStamp(id, row);
            }
        }

        private void AddStamp(ulong id, RowStamp row)
        {
            // First: when it throws, the row is still new to the next scan.
            if (!_isScanOfAll)
            {
                _rows.Found(id);
            }

            _stamps[id] = row;
            if (_slices.Length > 0)
            {
                _slices[id % (ulong)_slices.Length].Add(id);
            }
        }

        private void Forget(ulong id, List<ulong> removed)
        {
            if (!_stamps.Remove(id))
            {
                return;
            }

            if (_slices.Length > 0)
            {
                _slices[id % (ulong)_slices.Length].Remove(id);
            }

            removed.Add(id);
        }

        private void ClearTouched()
        {
            _touched.Clear();
            _touchedIds.Clear();
        }

        void ITable.List(List<ulong> ids)
        {
            ids.AddRange(_stamps.Keys);
        }

        void ITable.Changed(ulong since, ulong upTo, List<ulong> ids)
        {
            for (var i = _changes.After(since); i < _changes.Count; i++)
            {
                // A row changed twice goes once, for its latest change.
                var change = _changes[i];
                if (_stamps.TryGetValue(change.item, out var row) && row.version == change.version)
                {
                    ids.Add(change.item);
                }
            }
        }

        bool ITable.Write(ulong id, ulong since, ref bool whole, IBufferWriter<byte> into)
        {
            if (!_stamps.TryGetValue(id, out var row))
            {
                return false;
            }

            var isWritten = false;
            if (_rows.Has(id))
            {
                _writer.StartWrite(row, since, whole, into);
                _rows.Write(id, _writer);
                isWritten = _writer.EndWrite() || whole;
            }
            else
            {
                row.stale = true;
            }

            if (row.stale)
            {
                Touch(id);
            }

            return isWritten;
        }

        void ITable.Prune(ulong oldest)
        {
            _changes.Prune(oldest);
            if (oldest != ulong.MaxValue)
            {
                _writer.Oldest = oldest;
                return;
            }

            // No readers: the next one to join starts from a scan of everything.
            _stamps.Clear();
            ClearTouched();
            ComparesAll = true;
            foreach (var slice in _slices)
            {
                slice.Clear();
            }
        }

        void ITable.Apply(ulong id, bool whole, ReadOnlySpan<byte> row)
        {
            ReadParts(row);
            var parts = new RowParts(row, _parts, _goneParts, whole);
            if (_rows.Has(id))
            {
                _rows.Changed(id, parts);
            }
            else if (whole)
            {
                _rows.Added(id, parts);
            }
            else
            {
                throw new InvalidDataException("Changes for a row the client doesn't have.");
            }
        }

        // The row is a list of parts: name index and a "gone" bit, then the bytes of one that isn't gone.
        private void ReadParts(ReadOnlySpan<byte> row)
        {
            _parts.Clear();
            _goneParts.Clear();
            var reader = new WireReader(row);
            while (!reader.IsAtEnd)
            {
                var tag = reader.ReadVarint();
                var isGone = (tag & 1) != 0;
                var bytes = isGone ? default : reader.ReadBlock();
                if (reader.Failed || !_names.TryGet(tag >> 1, out var name))
                {
                    throw new InvalidDataException("The parts of the row can't be read.");
                }

                if (isGone)
                {
                    _goneParts.Add(name);
                }
                else
                {
                    _parts.Add((name, (reader.Position - bytes.Length)..reader.Position));
                }
            }
        }

        void ITable.Remove(ulong id)
        {
            if (_rows.Has(id))
            {
                _rows.Removed(id);
            }
        }

        void ITable.Applied()
        {
            _rows.Applied();
        }
    }
}
