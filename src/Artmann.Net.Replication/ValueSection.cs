using System.Buffers;

namespace Artmann.Net.Replication
{
    // One piece of state, sent whole. Its bytes are kept from the scan, so they are made once however
    // many readers there are.
    internal class ValueSection : Section
    {
        private readonly Action<IBufferWriter<byte>> _write;
        private readonly Action<ReadOnlySpan<byte>> _read;
        private readonly Func<ulong> _hash;
        private readonly bool _always;
        private readonly bool _onSignal;
        private readonly ReplicatedValue _value;
        private readonly ILogger _logger;

        private ArrayBufferWriter<byte> _bytes = new();
        private ArrayBufferWriter<byte> _next = new();
        private ulong _lastHash;

        // 0: not scanned yet.
        private ulong _version;

        public ValueSection(string name, Action<IBufferWriter<byte>> write, Action<ReadOnlySpan<byte>> read, bool always, Func<ulong> hash,
            bool onSignal, ReplicatedValue value, ILogger logger)
            : base(name)
        {
            _write = write;
            _read = read;
            _always = always;
            _hash = hash;
            _onSignal = onSignal;
            _value = value;
            _logger = logger;
        }

        public override void Scan(ulong version, bool all)
        {
            var isForced = _value.TakeSignal() || all;
            if (_onSignal && !isForced)
            {
                return;
            }

            Checks++;
            var hash = _hash?.Invoke() ?? 0;
            if (_hash != null && !isForced && hash == _lastHash)
            {
                return;
            }

            _lastHash = hash;
            _next.ResetWrittenCount();
            _write(_next);
            if (_version == 0 || !_next.WrittenSpan.SequenceEqual(_bytes.WrittenSpan))
            {
                (_bytes, _next) = (_next, _bytes);
                _version = version;
            }
        }

        public override bool Write(Reader reader, ulong upTo, IBufferWriter<byte> into)
        {
            if (!_always && _version <= reader.since)
            {
                return false;
            }

            into.Write(_bytes.WrittenSpan);
            return true;
        }

        public override bool Read(ReadOnlySpan<byte> bytes, bool apply)
        {
            if (!apply)
            {
                return true;
            }

            try
            {
                _read(bytes);
                return true;
            }
            catch (Exception e)
            {
                _logger?.Log(LogLevel.Error, $"Value '{Name}' could not be applied: {e}");
                return false;
            }
        }
    }
}
