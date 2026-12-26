using System.Buffers;

namespace Artmann.Net.Replication.Tests
{
    // A table that knows what changed from its own writes, and logs what a client does with it.
    public class StampedTable : ITable
    {
        public readonly SortedDictionary<ulong, string> rows = new();
        public readonly List<string> calls = new();
        public readonly HashSet<ulong> alwaysWhole = new();
        public readonly HashSet<ulong> failing = new();
        public ulong pruned;

        private readonly List<(ulong id, ulong version)> _stamps = new();
        private readonly List<ulong> _removed = new();
        private readonly Func<ulong> _now;

        public StampedTable(string name, Func<ulong> now)
        {
            Name = name;
            _now = now;
        }

        public string Name { get; }

        public void Set(ulong id, string row)
        {
            rows[id] = row;
            _stamps.Add((id, _now()));
        }

        public void Drop(ulong id)
        {
            rows.Remove(id);
            _removed.Add(id);
        }

        public void Scan(ulong version, bool all, List<ulong> removed)
        {
            removed.AddRange(_removed);
            _removed.Clear();
        }

        public void List(List<ulong> ids) => ids.AddRange(rows.Keys);

        public void Changed(ulong since, ulong upTo, List<ulong> ids)
        {
            foreach (var stamp in _stamps)
            {
                if (stamp.version > since && stamp.version <= upTo)
                {
                    ids.Add(stamp.id);
                }
            }
        }

        public bool Write(ulong id, ulong since, ref bool whole, IBufferWriter<byte> into)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                return false;
            }

            whole |= alwaysWhole.Contains(id);
            Codec.Write($"{row}@{since}", into);
            return true;
        }

        public void Prune(ulong oldest) => pruned = oldest;

        public void Apply(ulong id, bool whole, ReadOnlySpan<byte> row)
        {
            if (failing.Contains(id))
            {
                throw new InvalidOperationException("Failing row.");
            }

            var text = Codec.Read(row);
            rows[id] = text[..text.IndexOf('@')];
            calls.Add($"{Name} {(whole ? "whole" : "part")} {id} {text}");
        }

        public void Remove(ulong id)
        {
            rows.Remove(id);
            calls.Add($"{Name} removed {id}");
        }

        public void Applied() => calls.Add($"{Name} applied");
    }
}
