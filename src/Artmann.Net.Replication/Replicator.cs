using System.Buffers;

namespace Artmann.Net.Replication
{
    // Turns the host's state into bytes for each reader (a client), and those bytes back into state.
    // Sending them is the game's job. Declare the same things in the same order on the host and its
    // clients, before the first Join or Start. Not thread safe.
    //
    // Update: format, from, to, the names used in it, the number of sections and of messages. Then the
    // sections in the order declared and the messages in the order sent, each as the index of its name,
    // its length and its bytes.
    public class Replicator
    {
        private const byte Format = 2;

        private readonly ILogger _logger;
        private readonly INetCodec _codec;
        private readonly List<Section> _sections = new();
        private readonly Dictionary<string, Section> _sectionsByName = new();
        private readonly Dictionary<string, Channel> _channels = new();
        private readonly Dictionary<int, Reader> _readers = new();
        private readonly VersionedLog<(string channel, byte[] bytes)> _messages = new();

        private readonly NameTable _names = new();
        private readonly ArrayBufferWriter<byte> _update = new();
        private readonly ArrayBufferWriter<byte> _body = new();
        private readonly ArrayBufferWriter<byte> _section = new();

        // Host: the version of the last scan.
        private ulong _scanned;

        // Client: where the last update ended. 0 before Start.
        private ulong _applied;

        // Without a logger, nothing is logged. codec: turns the items, values and messages declared without a
        // write and a read of their own into bytes; the same on the host and its clients.
        public Replicator(ILogger logger = null, INetCodec codec = null)
        {
            _logger = logger;
            _codec = codec;
        }

        // Host: with no readers nothing is scanned or kept.
        public bool HasReaders => _readers.Count > 0;

        // Host: the version of a change made now, for a table that stamps its rows when they are written
        // to. The next scan covers it.
        public ulong NextVersion => _scanned + 1;

        // Host: removed ids and messages kept for readers that still need them. Those every reader has
        // passed go at the next scan.
        public int PendingRemovals => _sections.OfType<TableSection>().Sum(table => table.RemovalCount);
        public int PendingMessages => _messages.Count;

        // Host: rows the last scan compared in the compared tables: its cost, which grows with the world.
        public int LastScanRows => _sections.Sum(section => section.LastScanRows);

        // Host: what finding the changes of one table or value has cost so far: rows compared, or times
        // the value was hashed or written.
        public long ChecksOf(string name) => _sectionsByName[name].Checks;

        // rowsPerUpdate: rows over it wait for later updates. 0 for no limit.
        public void Add(ITable table, int rowsPerUpdate = 0)
        {
            Add(new TableSection(table, rowsPerUpdate, _logger));
        }

        // sweep: how many scans it takes to compare every row. 1 compares all of them each scan; 0 only
        // the touched ones, or all after a signal.
        public ComparedTable AddCompared(string name, IRows rows, int sweep = 1, int rowsPerUpdate = 0)
        {
            var table = new ComparedTable(name, rows, sweep, _names);
            Add(table, rowsPerUpdate);
            return table;
        }

        // hash: changes when an item does, in place of a hash of its bytes.
        public MapTable<T> AddMap<T>(string name, Func<IDictionary<ulong, T>> items, Action<T, IBufferWriter<byte>> write, Func<ReadOnlySpan<byte>, T> read,
            Func<T, ulong> hash = null, int sweep = 1, int rowsPerUpdate = 0)
        {
            var map = new MapTable<T>(items, write, read, hash);
            map.Table = AddCompared(name, map, sweep, rowsPerUpdate);
            return map;
        }

        // The same, with the replicator's codec for the items.
        public MapTable<T> AddMap<T>(string name, Func<IDictionary<ulong, T>> items, Func<T, ulong> hash = null, int sweep = 1,
            int rowsPerUpdate = 0)
        {
            var codec = CodecFor(name);
            return AddMap(name, items, (item, into) => codec.Write(item, into), bytes => codec.Read<T>(bytes), hash, sweep, rowsPerUpdate);
        }

        // State sent whole when it changed. hash: changes when the value does, so it isn't written just
        // to compare it. always: sent with every update, which makes one every time. onSignal: a scan
        // looks at it only after a Signal, or when a reader joins.
        public ReplicatedValue AddValue(string name, Action<IBufferWriter<byte>> write, Action<ReadOnlySpan<byte>> read, bool always = false,
            Func<ulong> hash = null, bool onSignal = false)
        {
            var section = new ValueSection(name, write, read, always, hash, onSignal, _logger);
            Add(section);
            return section.Value;
        }

        // The same, with the replicator's codec for the value: get reads it on the host, set puts it on a client.
        public ReplicatedValue AddValue<T>(string name, Func<T> get, Action<T> set, bool always = false, Func<ulong> hash = null,
            bool onSignal = false)
        {
            var codec = CodecFor(name);
            return AddValue(name, into => codec.Write(get(), into), bytes => set(codec.Read<T>(bytes)), always, hash, onSignal);
        }

        public Channel<T> AddChannel<T>(string name, Action<T, IBufferWriter<byte>> write, Func<ReadOnlySpan<byte>, T> read)
        {
            var channel = new Channel<T>(name, this, write, read);
            _channels.Add(name, channel);
            return channel;
        }

        // The same, with the replicator's codec for the messages.
        public Channel<T> AddChannel<T>(string name)
        {
            var codec = CodecFor(name);
            return AddChannel<T>(name, (message, into) => codec.Write(message, into), bytes => codec.Read<T>(bytes));
        }

        private INetCodec CodecFor(string name)
        {
            return _codec ?? throw new InvalidOperationException($"'{name}' has no write and read of its own, and the replicator was given no codec.");
        }

        private void Add(Section section)
        {
            _sectionsByName.Add(section.Name, section);
            _sections.Add(section);
        }

        // Host: finds what changed. Once a send round, before the readers' updates are written.
        public void Scan()
        {
            if (!HasReaders)
            {
                return;
            }

            Prune(_readers.Values.Min(reader => reader.since));
            ScanSections(all: false);
        }

        private void ScanSections(bool all)
        {
            var version = NextVersion;
            foreach (var section in _sections)
            {
                section.Scan(version, all);
            }

            _scanned = version;
        }

        // Host: the reader gets what changes from now on. Call it in the frame its snapshot is written,
        // and put the version in there. Scans everything: a change not scanned yet is in the snapshot,
        // and if it was undone before the next scan, the reader would never hear of it. Every reader that
        // joined must Leave.
        public ulong Join(int readerId)
        {
            Leave(readerId);
            ScanSections(all: true);
            var reader = new Reader { since = _scanned, sent = _scanned };
            _readers[readerId] = reader;
            foreach (var section in _sections)
            {
                section.Join(reader);
            }

            return _scanned;
        }

        // Host: call it when the reader's player is gone (the session's PlayerLeft). For a reader that never
        // leaves, every later removal, change and message is kept, and the scans go on. An unknown id is fine.
        public void Leave(int readerId)
        {
            if (!_readers.Remove(readerId, out var reader))
            {
                return;
            }

            foreach (var section in _sections)
            {
                section.Leave(reader);
            }

            if (!HasReaders)
            {
                Prune(ulong.MaxValue);
            }
        }

        private void Prune(ulong oldest)
        {
            _messages.Prune(oldest);
            foreach (var section in _sections)
            {
                section.Prune(oldest);
            }
        }

        internal void Queue(string channel, byte[] bytes)
        {
            _messages.Add((channel, bytes), NextVersion);
        }

        // Host: what the last scans found that this reader doesn't have. Null when there is nothing.
        public byte[] Write(int readerId)
        {
            var reader = _readers[readerId];
            var upTo = _scanned;
            _names.Clear();
            _body.ResetWrittenCount();
            var sections = WriteSections(reader, upTo);
            var messages = WriteMessages(reader, upTo);
            reader.since = upTo;
            if (sections + messages == 0)
            {
                return null;
            }

            _update.ResetWrittenCount();
            Wire.WriteVarint(_update, Format);
            Wire.WriteVarint(_update, reader.sent);
            Wire.WriteVarint(_update, upTo);
            _names.Write(_update);
            Wire.WriteVarint(_update, (ulong)sections);
            Wire.WriteVarint(_update, (ulong)messages);
            _update.Write(_body.WrittenSpan);
            reader.sent = upTo;
            return _update.WrittenSpan.ToArray();
        }

        private int WriteSections(Reader reader, ulong upTo)
        {
            var count = 0;
            var i = 0;
            try
            {
                for (; i < _sections.Count; i++)
                {
                    _section.ResetWrittenCount();
                    if (_sections[i].Write(reader, upTo, _section))
                    {
                        WriteNamed(_sections[i].Name, _section.WrittenSpan);
                        count++;
                    }
                }
            }
            catch
            {
                // The game's code threw. The reader gets nothing, so its next update has all of this one.
                for (; i >= 0; i--)
                {
                    _sections[i].UndoWrite(reader);
                }

                throw;
            }

            return count;
        }

        private int WriteMessages(Reader reader, ulong upTo)
        {
            var count = 0;
            for (var i = _messages.After(reader.since); i < _messages.Count; i++)
            {
                // Sent after the scan: it may be about state that isn't in this update.
                var (message, version) = _messages[i];
                if (version > upTo)
                {
                    break;
                }

                WriteNamed(message.channel, message.bytes);
                count++;
            }

            return count;
        }

        private void WriteNamed(string name, ReadOnlySpan<byte> bytes)
        {
            Wire.WriteVarint(_body, (ulong)_names.IndexOf(name));
            Wire.WriteBlock(_body, bytes);
        }

        // Client: the version from the snapshot.
        public void Start(ulong version)
        {
            _applied = version;
        }

        // Client: false when something was wrong, which is logged; the client should join again then.
        // An update that can't be read is not applied at all. One that can is applied as far as it goes:
        // a row, value or message that fails, or has a name nobody declared, is left out.
        public bool Apply(ReadOnlySpan<byte> update)
        {
            if (_applied == 0)
            {
                return Fail("An update came before the snapshot's version was set.");
            }

            var reader = new WireReader(update);
            var format = reader.ReadVarint();
            if (format != Format)
            {
                return Fail($"An update has format {format}, not {Format}.");
            }

            var from = reader.ReadVarint();
            var to = reader.ReadVarint();
            _names.Read(ref reader);
            if (!Read(reader, apply: false))
            {
                return Fail($"An update of {update.Length} bytes can't be read. None of it was applied.");
            }

            var isFine = from == _applied || Fail($"Version gap: expected an update from {_applied}, got one from {from}.");
            _applied = to;
            return Read(reader, apply: true) && isFine;
        }

        // For diagnostics: the versions an update goes from and to. False when it isn't an update.
        public static bool TryReadVersions(ReadOnlySpan<byte> update, out ulong from, out ulong to)
        {
            var reader = new WireReader(update);
            var isUpdate = reader.ReadVarint() == Format;
            from = reader.ReadVarint();
            to = reader.ReadVarint();
            return isUpdate && !reader.Failed;
        }

        // For diagnostics: the tables, values and messages in an update, in its order, without applying it.
        // Null when it can't be read.
        public static IReadOnlyList<UpdatePart> PartsOf(ReadOnlySpan<byte> update)
        {
            var reader = new WireReader(update);
            if (reader.ReadVarint() != Format)
            {
                return null;
            }

            // The versions.
            reader.ReadVarint();
            reader.ReadVarint();
            var names = new NameTable();
            names.Read(ref reader);
            var sections = reader.ReadVarint();
            var messages = reader.ReadVarint();
            var parts = new List<UpdatePart>();
            for (; sections > 0 && !reader.Failed; sections--)
            {
                parts.Add(new UpdatePart(reader.ReadName(names), reader.ReadBlock().Length, IsMessage: false));
            }

            for (; messages > 0 && !reader.Failed; messages--)
            {
                parts.Add(new UpdatePart(reader.ReadName(names), reader.ReadBlock().Length, IsMessage: true));
            }

            return reader.Failed || !reader.IsAtEnd ? null : parts;
        }

        // Twice over the same bytes: first to check them, then to apply them.
        private bool Read(WireReader reader, bool apply)
        {
            var isFine = true;
            var sections = reader.ReadVarint();
            var messages = reader.ReadVarint();
            for (; sections > 0 && !reader.Failed; sections--)
            {
                var name = reader.ReadName(_names);
                var bytes = reader.ReadBlock();
                if (reader.Failed)
                {
                    return false;
                }

                if (_sectionsByName.TryGetValue(name, out var section))
                {
                    isFine &= section.Read(bytes, apply);
                }
                else if (apply)
                {
                    isFine = Fail($"An update has a table or value '{name}' that isn't declared.");
                }
            }

            for (; messages > 0 && !reader.Failed; messages--)
            {
                var name = reader.ReadName(_names);
                var bytes = reader.ReadBlock();
                if (apply)
                {
                    isFine &= Receive(name, bytes);
                }
            }

            return isFine && !reader.Failed && reader.IsAtEnd;
        }

        private bool Receive(string name, ReadOnlySpan<byte> bytes)
        {
            if (!_channels.TryGetValue(name, out var channel))
            {
                return Fail($"An update has a message for a channel '{name}' that isn't declared.");
            }

            try
            {
                channel.Receive(bytes);
                return true;
            }
            catch (Exception e)
            {
                return Fail($"A message of '{name}' could not be handled: {e}");
            }
        }

        private bool Fail(string message)
        {
            _logger?.Log(LogLevel.Error, message);
            return false;
        }
    }
}
