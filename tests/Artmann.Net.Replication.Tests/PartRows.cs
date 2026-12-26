namespace Artmann.Net.Replication.Tests
{
    // Rows of named parts, with every callback logged.
    public class PartRows : IRows
    {
        public readonly SortedDictionary<ulong, SortedDictionary<string, string>> rows = new();
        public readonly List<string> calls = new();

        // Names of parts that throw when they are written.
        public readonly HashSet<string> failing = new();

        public int Count => rows.Count;

        public bool Has(ulong id) => rows.ContainsKey(id);

        public void List(List<ulong> ids) => ids.AddRange(rows.Keys);

        public void Set(ulong id, string part, string value)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                rows[id] = row = new();
            }

            row[part] = value;
        }

        public void Write(ulong id, PartWriter parts)
        {
            foreach (var (name, value) in rows[id])
            {
                if (failing.Contains(name))
                {
                    throw new InvalidOperationException("Failing part.");
                }

                Codec.Write(value, parts.Begin(name));
            }
        }

        public void Added(ulong id, RowParts parts)
        {
            rows[id] = new();
            Take("added", id, parts);
        }

        public void Changed(ulong id, RowParts parts)
        {
            if (parts.IsWhole)
            {
                rows[id].Clear();
            }

            Take("changed", id, parts);
        }

        private void Take(string what, ulong id, RowParts parts)
        {
            var call = $"{what} {id}";
            for (var i = 0; i < parts.Count; i++)
            {
                rows[id][parts.Name(i)] = Codec.Read(parts.Bytes(i));
                call += $" {parts.Name(i)}";
            }

            foreach (var gone in parts.Gone)
            {
                rows[id].Remove(gone);
                call += $" -{gone}";
            }

            calls.Add(call);
        }

        public void Removed(ulong id)
        {
            rows.Remove(id);
            calls.Add($"removed {id}");
        }

        public string Dump()
        {
            return string.Join("; ", rows.Select(row => $"{row.Key}: {string.Join(", ", row.Value.Select(part => $"{part.Key}={part.Value}"))}"));
        }
    }
}
