using System.Buffers;

namespace Artmann.Net.Replication
{
    // What the library keeps for a table: the rows each reader has, the removed ids, and the rows that
    // wait for a later update.
    internal class TableSection : Section
    {
        private readonly ITable _table;
        private readonly int _rowsPerUpdate;
        private readonly VersionedLog<ulong> _removals = new();
        private readonly Dictionary<Reader, ReaderRows> _readers = new();

        private readonly ArrayBufferWriter<byte> _rows = new();
        private readonly ArrayBufferWriter<byte> _row = new();
        private readonly List<ulong> _ids = new();
        private readonly List<ulong> _removed = new();
        private readonly List<(ulong id, ulong since)> _due = new();

        // Ids the last Write added to the reader's known rows or took out, in there twice after both.
        private readonly List<ulong> _flipped = new();

        public TableSection(ITable table, int rowsPerUpdate, ILogger logger)
            : base(table.Name, logger)
        {
            _table = table;
            _rowsPerUpdate = rowsPerUpdate;
        }

        public int RemovalCount => _removals.Count;

        public override void Scan(ulong version, bool all)
        {
            _ids.Clear();
            try
            {
                _table.Scan(version, all, _ids);
            }
            finally
            {
                // Also when it threw: the table tells of a removed row only once.
                foreach (var id in _ids)
                {
                    _removals.Add(id, version);
                }
            }

            if (_table is ComparedTable compared)
            {
                LastScanRows = compared.LastScanRows;
                Checks += LastScanRows;
            }
        }

        // Every row there is now came with the reader's snapshot.
        public override void Join(Reader reader)
        {
            _ids.Clear();
            _table.List(_ids);
            var rows = new ReaderRows();
            rows.known.UnionWith(_ids);
            _readers[reader] = rows;
        }

        public override void Leave(Reader reader)
        {
            _readers.Remove(reader);
        }

        public override void Prune(ulong oldest)
        {
            _removals.Prune(oldest);

            // A waiting row is written with its changes since it began to wait.
            foreach (var rows in _readers.Values)
            {
                if (rows.waiting.TryPeek(out var first))
                {
                    oldest = Math.Min(oldest, first.since);
                }
            }

            _table.Prune(oldest);
        }

        // The removed ids, then the rows by id: a new row may stand where a removed one stood. Ids are written as the
        // step from the one before.
        public override bool Write(Reader reader, ulong upTo, IBufferWriter<byte> into)
        {
            var rows = _readers[reader];
            _flipped.Clear();
            _due.Clear();
            TakeRemovals(rows, reader.since);
            TakeDueRows(rows, reader.since, upTo);
            var count = WriteRows(rows);

            // An id that is back already was written whole, which replaces the old row.
            var kept = 0;
            for (var i = 0; i < _removed.Count; i++)
            {
                if (!rows.known.Contains(_removed[i]))
                {
                    _removed[kept++] = _removed[i];
                }
            }

            _removed.RemoveRange(kept, _removed.Count - kept);
            if (count == 0 && kept == 0)
            {
                return false;
            }

            Wire.WriteVarint(into, (ulong)kept);
            _removed.Sort();
            var previous = 0UL;
            foreach (var id in _removed)
            {
                Wire.WriteVarint(into, id - previous);
                previous = id;
            }

            Wire.WriteVarint(into, (ulong)count);
            into.Write(_rows.WrittenSpan);
            return true;
        }

        // The removals and changes since the reader's place are found again, but not the rows that waited:
        // they go back to the front.
        public override void UndoWrite(Reader reader)
        {
            var rows = _readers[reader];
            foreach (var id in _flipped)
            {
                if (!rows.known.Remove(id))
                {
                    rows.known.Add(id);
                }
            }

            if (_rowsPerUpdate == 0 || _due.Count == 0)
            {
                return;
            }

            var later = rows.waiting.ToArray();
            rows.waiting.Clear();

            // The oldest first, which Prune goes by.
            _due.Sort(static (a, b) => a.since.CompareTo(b.since));
            foreach (var row in _due)
            {
                rows.waitingIds.Add(row.id);
                rows.waiting.Enqueue(row);
            }

            foreach (var row in later)
            {
                rows.waiting.Enqueue(row);
            }
        }

        private void TakeRemovals(ReaderRows rows, ulong since)
        {
            _removed.Clear();
            for (var i = _removals.After(since); i < _removals.Count; i++)
            {
                var id = _removals[i].item;
                rows.waitingIds.Remove(id);
                if (rows.known.Remove(id))
                {
                    _removed.Add(id);
                    _flipped.Add(id);
                }
            }
        }

        private void TakeDueRows(ReaderRows rows, ulong since, ulong upTo)
        {
            _ids.Clear();
            _table.Changed(since, upTo, _ids);
            foreach (var id in _ids)
            {
                if (_rowsPerUpdate == 0)
                {
                    _due.Add((id, since));
                }
                else if (rows.waitingIds.Add(id))
                {
                    rows.waiting.Enqueue((id, since));
                }
            }

            while (_due.Count < _rowsPerUpdate && rows.waiting.TryDequeue(out var row))
            {
                // Not in the ids: removed while it waited.
                if (rows.waitingIds.Remove(row.id))
                {
                    _due.Add(row);
                }
            }

            _due.Sort(static (a, b) => a.id.CompareTo(b.id));
        }

        private int WriteRows(ReaderRows rows)
        {
            _rows.ResetWrittenCount();
            var count = 0;
            var previous = 0UL;
            for (var i = 0; i < _due.Count; i++)
            {
                var (id, since) = _due[i];
                if (i > 0 && id == _due[i - 1].id)
                {
                    continue;
                }

                _row.ResetWrittenCount();
                var whole = !rows.known.Contains(id);
                if (!_table.Write(id, since, ref whole, _row))
                {
                    continue;
                }

                if (rows.known.Add(id))
                {
                    _flipped.Add(id);
                }

                Wire.WriteVarint(_rows, id - previous);
                Wire.WriteVarint(_rows, ((ulong)_row.WrittenCount << 1) | (whole ? 1UL : 0UL));
                _rows.Write(_row.WrittenSpan);
                previous = id;
                count++;
            }

            return count;
        }

        public override bool Read(ReadOnlySpan<byte> bytes, bool apply)
        {
            var isFine = true;
            var reader = new WireReader(bytes);
            var id = 0UL;
            for (var left = reader.ReadVarint(); left > 0 && !reader.Failed; left--)
            {
                id += reader.ReadVarint();
                if (apply)
                {
                    isFine &= RemoveRow(id);
                }
            }

            id = 0;
            for (var left = reader.ReadVarint(); left > 0 && !reader.Failed; left--)
            {
                id += reader.ReadVarint();
                var header = reader.ReadVarint();
                var row = reader.ReadBytes(header >> 1);
                if (apply)
                {
                    isFine &= ApplyRow(id, (header & 1) != 0, row);
                }
            }

            if (apply)
            {
                isFine &= EndApply();
            }

            return isFine && !reader.Failed && reader.IsAtEnd;
        }

        private bool ApplyRow(ulong id, bool whole, ReadOnlySpan<byte> row)
        {
            try
            {
                _table.Apply(id, whole, row);
                return true;
            }
            catch (Exception e)
            {
                return Fail($"Row {id} of '{Name}' could not be applied: {e}");
            }
        }

        private bool RemoveRow(ulong id)
        {
            try
            {
                _table.Remove(id);
                return true;
            }
            catch (Exception e)
            {
                return Fail($"Row {id} of '{Name}' could not be removed: {e}");
            }
        }

        private bool EndApply()
        {
            try
            {
                _table.Applied();
                return true;
            }
            catch (Exception e)
            {
                return Fail($"Table '{Name}' failed after an update: {e}");
            }
        }

        private class ReaderRows
        {
            // Sent rows, and those of its snapshot. A row not in here is written whole.
            public readonly HashSet<ulong> known = new();

            // Rows over the limit, first come first served. The ids merge edits to the same row.
            public readonly Queue<(ulong id, ulong since)> waiting = new();
            public readonly HashSet<ulong> waitingIds = new();
        }
    }
}
