using System.Buffers;

namespace Artmann.Net.Replication
{
    // What the library keeps for a table: the rows each reader has, the removed ids, and the rows that
    // wait for a later update.
    internal class TableSection : Section
    {
        private readonly ITable _table;
        private readonly int _rowsPerUpdate;
        private readonly ILogger _logger;
        private readonly VersionedLog<ulong> _removals = new();
        private readonly Dictionary<Reader, ReaderRows> _readers = new();

        private readonly ArrayBufferWriter<byte> _rows = new();
        private readonly ArrayBufferWriter<byte> _row = new();
        private readonly List<ulong> _ids = new();
        private readonly List<ulong> _removed = new();
        private readonly List<DueRow> _due = new();

        public TableSection(ITable table, int rowsPerUpdate, ILogger logger)
            : base(table.Name)
        {
            _table = table;
            _rowsPerUpdate = rowsPerUpdate;
            _logger = logger;
        }

        public int RemovalCount => _removals.Count;

        public override void Scan(ulong version, bool all)
        {
            _ids.Clear();
            _table.Scan(version, all, _ids);
            if (_table is ComparedTable compared)
            {
                LastScanRows = compared.LastScanRows;
                Checks += LastScanRows;
            }

            foreach (var id in _ids)
            {
                _removals.Add(id, version);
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
                }
            }
        }

        private void TakeDueRows(ReaderRows rows, ulong since, ulong upTo)
        {
            _ids.Clear();
            _due.Clear();
            _table.Changed(since, upTo, _ids);
            foreach (var id in _ids)
            {
                var row = new DueRow { id = id, since = since };
                if (_rowsPerUpdate == 0)
                {
                    _due.Add(row);
                }
                else if (rows.waitingIds.Add(id))
                {
                    rows.waiting.Enqueue(row);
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
                var id = _due[i].id;
                if (i > 0 && id == _due[i - 1].id)
                {
                    continue;
                }

                _row.ResetWrittenCount();
                var whole = !rows.known.Contains(id);
                if (!_table.Write(id, _due[i].since, ref whole, _row))
                {
                    continue;
                }

                rows.known.Add(id);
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

        private bool Fail(string message)
        {
            _logger?.Log(LogLevel.Error, message);
            return false;
        }

        private class ReaderRows
        {
            // Sent rows, and those of its snapshot. A row not in here is written whole.
            public readonly HashSet<ulong> known = new();

            // Rows over the limit, first come first served. The ids merge edits to the same row.
            public readonly Queue<DueRow> waiting = new();
            public readonly HashSet<ulong> waitingIds = new();
        }

        private struct DueRow
        {
            public ulong id;
            public ulong since;
        }
    }
}
