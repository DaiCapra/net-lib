using System.Buffers;

namespace Artmann.Net.Replication
{
    // Rows with ids. What the bytes of a row hold is the table's own business. Most tables are a
    // ComparedTable or a MapTable; write one only where comparing is too slow.
    public interface ITable
    {
        // The same on the host and its clients.
        string Name { get; }

        // Host: stamps what changed since the last scan with this version, and adds the ids of the rows
        // that are gone. With all, nothing may be left for a later scan: a reader is joining. Not called
        // while there are no readers.
        void Scan(ulong version, bool all, List<ulong> removed);

        // Host: adds the id of every row there is, right after a scan.
        void List(List<ulong> ids);

        // Host: adds the rows changed in (since, upTo], new ones too. In any order; an id may come twice.
        void Changed(ulong since, ulong upTo, List<ulong> ids);

        // Host: writes the whole row, or what changed in it after since. A table can set whole to send
        // all of a row the reader has. False when there is nothing to send.
        bool Write(ulong id, ulong since, ref bool whole, IBufferWriter<byte> into);

        // Host: no reader asks for changes up to oldest again. ulong.MaxValue when the last reader left.
        void Prune(ulong oldest)
        {
        }

        // Client: a whole row can be one the client has, when its id was removed and used again.
        void Apply(ulong id, bool whole, ReadOnlySpan<byte> row);

        // Client: the row may be unknown.
        void Remove(ulong id);

        // Client: after the removals and rows of one update. The removals come first.
        void Applied()
        {
        }
    }
}
