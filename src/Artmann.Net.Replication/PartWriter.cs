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

        // The row was stale when its compare began: every part counts as changed.
        private bool _wasStale;

        // The open part. -1 before the first.
        private int _part;

        // The game's own hash of the open part, if it gave one.
        private ulong? _hash;
        private bool _found;

        internal PartWriter(NameTable names)
        {
            _names = names;
        }

        // No reader asks for changes up to here again, so a compare drops the parts gone by then.
        internal ulong Oldest { get; set; }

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
            _hash = hash;
            into = _bytes;
            ref var part = ref _row.parts[_part];
            return IsWanted(part) && !IsKept(part, hash);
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

            // Until the end: a compare that threw has stamped some parts already, and is done over.
            _wasStale = row.stale;
            row.stale = true;
        }

        // True when a part changed, came or went.
        internal bool EndCompare()
        {
            Close();
            var kept = 0;
            for (var i = 0; i < _row.count; i++)
            {
                // One gone before counts too in a stale row: it may have been sent when it was back for a while.
                ref var part = ref _row.parts[i];
                if (!part.seen && (!part.gone || _wasStale))
                {
                    part.gone = true;
                    part.version = _version;
                    _found = true;
                }

                if (part.gone && part.version <= Oldest)
                {
                    continue;
                }

                if (kept != i)
                {
                    _row.parts[kept] = part;
                }

                kept++;
            }

            _row.count = kept;
            _row.stale = false;

            // A stale row without parts may not have been sent at all.
            return _found || _wasStale;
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
            _hash = null;
            _bytes.ResetWrittenCount();
        }

        private void Close()
        {
            if (_part < 0)
            {
                return;
            }

            ref var part = ref _row.parts[_part];
            if (_into != null && !IsWanted(part))
            {
                return;
            }

            var hash = _hash ?? Hasher.Hash(_bytes.WrittenSpan);
            var isChanged = part.version == 0 || part.gone || part.hash != hash;
            if (_into != null)
            {
                Wire.WriteVarint(_into, (ulong)_names.IndexOf(part.name) << 1);
                Wire.WriteBlock(_into, _hash == null ? _bytes.WrittenSpan : Kept(ref part, hash));
                _found = true;
                _row.stale |= isChanged;
            }
            else if (isChanged || _wasStale)
            {
                part.hash = hash;
                part.version = _version;
                part.gone = false;
                _found = true;
            }
        }

        // The part's bytes, kept now if this is the first reader to get them.
        private ReadOnlySpan<byte> Kept(ref PartStamp part, ulong hash)
        {
            if (!IsKept(part, hash))
            {
                part.keptRound = _round;
                part.keptHash = hash;
                part.keptStart = _kept.WrittenCount;
                part.keptLength = _bytes.WrittenCount;
                _kept.Write(_bytes.WrittenSpan);
            }

            return _kept.WrittenSpan.Slice(part.keptStart, part.keptLength);
        }

        private bool IsKept(in PartStamp part, ulong hash) => part.keptRound == _round && part.keptHash == hash;

        // Never while comparing.
        private bool IsWanted(in PartStamp part) => _into != null && (_whole || part.version > _since);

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

            // Whole: a dropped part can have stood here.
            _row.parts[_row.count] = new PartStamp { name = name };
            return _row.count++;
        }
    }
}
