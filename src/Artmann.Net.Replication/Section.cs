using System.Buffers;

namespace Artmann.Net.Replication
{
    // A declared table or value, as the replicator handles it.
    internal abstract class Section
    {
        protected Section(string name)
        {
            Name = name;
        }

        public string Name { get; }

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

        // Without apply, only checks that the bytes can be read. False when something was wrong.
        public abstract bool Read(ReadOnlySpan<byte> bytes, bool apply);
    }
}
