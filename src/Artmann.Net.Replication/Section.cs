using System.Buffers;

namespace Artmann.Net.Replication
{
    // A declared table or value, as the replicator handles it.
    internal abstract class Section
    {
        private readonly ILogger _logger;

        protected Section(string name, ILogger logger)
        {
            Name = name;
            _logger = logger;
        }

        public string Name { get; }

        // Host: rows the last scan compared. 0 for a value.
        public int LastScanRows { get; protected set; }

        // Host: rows compared, or times the value was hashed or written, in all scans.
        public long Checks { get; protected set; }

        public abstract void Scan(ulong version, bool all);

        public virtual void Join(Reader reader)
        {
        }

        public virtual void Leave(Reader reader)
        {
        }

        public virtual void Prune(ulong oldest)
        {
        }

        // Writes the reader's share. False when there is none.
        public abstract bool Write(Reader reader, ulong upTo, IBufferWriter<byte> into);

        // The last Write, which was for this reader, won't be sent. Also after one that threw.
        public virtual void UndoWrite(Reader reader)
        {
        }

        // Without apply, only checks that the bytes can be read. False when something was wrong.
        public abstract bool Read(ReadOnlySpan<byte> bytes, bool apply);

        protected bool Fail(string message)
        {
            _logger?.Log(LogLevel.Error, message);
            return false;
        }
    }
}
