using System.Buffers;
using System.Text;

namespace Artmann.Net.Replication
{
    // The names used in one update (tables, values, channels, parts). Each is sent once, and the rest
    // of the update refers to it by its index.
    internal class NameTable
    {
        private readonly List<string> _names = new();
        private readonly Dictionary<string, int> _indexes = new();

        public void Clear()
        {
            _names.Clear();
            _indexes.Clear();
        }

        public int IndexOf(string name)
        {
            if (!_indexes.TryGetValue(name, out var index))
            {
                index = _names.Count;
                _names.Add(name);
                _indexes[name] = index;
            }

            return index;
        }

        public bool TryGet(ulong index, out string name)
        {
            name = index < (ulong)_names.Count ? _names[(int)index] : null;
            return name != null;
        }

        public void Write(IBufferWriter<byte> into)
        {
            Wire.WriteVarint(into, (ulong)_names.Count);
            foreach (var name in _names)
            {
                Wire.WriteVarint(into, (ulong)Encoding.UTF8.GetByteCount(name));
                Encoding.UTF8.GetBytes(name, into);
            }
        }

        public void Read(ref WireReader reader)
        {
            Clear();
            for (var left = reader.ReadVarint(); left > 0 && !reader.Failed; left--)
            {
                _names.Add(Encoding.UTF8.GetString(reader.ReadBlock()));
            }
        }
    }
}
