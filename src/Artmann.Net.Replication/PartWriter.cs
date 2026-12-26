using System.Buffers;

namespace Artmann.Net.Replication
{
    // Takes the parts of one row from the game, to compare them or to send the ones a reader lacks.
    // A part ends when the next one begins.
    public class PartWriter
    {
        private readonly NameTable _names;
        private readonly ArrayBufferWriter<byte> _bytes = new();

        // The bytes of the parts with a hash written since the last scan, so such a part is made once
        // however many readers get it.
        private readonly ArrayBufferWriter<byte> _kept = new();
        private int _round;

        private RowStamp _row;

        // Null while comparing.
        private IBufferWriter<byte> _into;
        private ulong _version;
        private ulong _since;
        private bool _whole;

        private int _part;
        private bool _isOpen;
        private bool _hasHash;
        private ulong _hash;
        private bool _isKept;
        private bool _found;

        internal PartWriter(NameTable names)
        {
            _names = names;
        }

        // Write the part's bytes to the result.
        public IBufferWriter<byte> Begin(string name)
        {
            Open(name);
            return _bytes;
        }

        // A part with a hash of the game's own, which must change when the part does. Write its bytes
        // only when this returns true.
        public bool Begin(string name, ulong hash, out IBufferWriter<byte> into)
        {
            Open(name);
            _hasHash = true;
            _hash = hash;
            into = _bytes;
            ref var part = ref _row.parts[_part];
            if (_into == null || !IsWanted(part))
            {
                return false;
            }

            _isKept = part.keptRound == _round && part.keptHash == hash;
            return !_isKept;
        }

        // A scan begins: the bytes kept for the last one's readers go.
        internal void StartScan()
        {
            _round++;
            _kept.ResetWrittenCount();
        }

        internal void StartCompare(RowStamp row, ulong version)
        {
            Start(row);
            _into = null;
            _version = version;
        }

        // True when a part changed, came or went.
        internal bool EndCompare()
        {
            Close();
            for (var i = 0; i < _row.count; i++)
            {
                ref var part = ref _row.parts[i];
                if (!part.seen && !part.gone)
                {
                    part.gone = true;
                    part.version = _version;
                    _found = true;
                }
            }

            _row.stale = false;
            return _found;
        }

        internal void StartWrite(RowStamp row, ulong since, bool whole, IBufferWriter<byte> into)
        {
            Start(row);
            _into = into;
            _since = since;
            _whole = whole;
        }

        // True when something was written.
        internal bool EndWrite()
        {
            Close();
            for (var i = 0; i < _row.count; i++)
            {
                ref var part = ref _row.parts[i];
                if (part.seen)
                {
                    continue;
                }

                if (!part.gone)
                {
                    _row.stale = true;
                }
                else if (!_whole && part.version > _since)
                {
                    Wire.WriteVarint(_into, ((ulong)_names.IndexOf(part.name) << 1) | 1);
                    _found = true;
                }
            }

            return _found;
        }

        private void Start(RowStamp row)
        {
            _row = row;
            _part = -1;
            _isOpen = false;
            _found = false;
            for (var i = 0; i < row.count; i++)
            {
                row.parts[i].seen = false;
            }
        }

        private void Open(string name)
        {
            Close();
            _part = Find(name);
            ref var part = ref _row.parts[_part];
            if (part.seen)
            {
                throw new InvalidOperationException($"A row has two parts named '{name}'.");
            }

            part.seen = true;
            _isOpen = true;
            _hasHash = false;
            _isKept = false;
            _bytes.ResetWrittenCount();
        }

        private void Close()
        {
            if (!_isOpen)
            {
                return;
            }

            _isOpen = false;
            ref var part = ref _row.parts[_part];
            var isWritten = _into != null && IsWanted(part);
            if (_into != null && !isWritten)
            {
                return;
            }

            var hash = _hasHash ? _hash : Hasher.Hash(_bytes.WrittenSpan);
            var isChanged = part.version == 0 || part.gone || part.hash != hash;
            if (isWritten)
            {
                Wire.WriteVarint(_into, (ulong)_names.IndexOf(part.name) << 1);
                if (_hasHash && !_isKept)
                {
                    Keep(ref part);
                }

                Wire.WriteBlock(_into, _hasHash ? _kept.WrittenSpan.Slice(part.keptStart, part.keptLength) : _bytes.WrittenSpan);
                _found = true;
                _row.stale |= isChanged;
            }
            else if (isChanged || _row.stale)
            {
                part.hash = hash;
                part.version = _version;
                part.gone = false;
                _found = true;
            }
        }

        private void Keep(ref PartStamp part)
        {
            part.keptRound = _round;
            part.keptHash = _hash;
            part.keptStart = _kept.WrittenCount;
            part.keptLength = _bytes.WrittenCount;
            _kept.Write(_bytes.WrittenSpan);
        }

        private bool IsWanted(in PartStamp part) => _whole || part.version > _since;

        // Rows write their parts in the same order nearly always, so the next one is tried first.
        private int Find(string name)
        {
            var next = _part + 1;
            if (next < _row.count && _row.parts[next].name == name)
            {
                return next;
            }

            for (var i = 0; i < _row.count; i++)
            {
                if (_row.parts[i].name == name)
                {
                    return i;
                }
            }

            if (_row.count == _row.parts.Length)
            {
                Array.Resize(ref _row.parts, _row.count * 2);
            }

            _row.parts[_row.count].name = name;
            return _row.count++;
        }
    }
}
