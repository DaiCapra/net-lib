namespace Artmann.Net.Replication
{
    // The game's side of a ComparedTable: rows made of named parts. A row's parts can come and go.
    public interface IRows
    {
        int Count { get; }

        bool Has(ulong id);

        // Host: adds the id of every row.
        void List(List<ulong> ids);

        // Host: writes every part of the row, each name once. Also called just to compare.
        void Write(ulong id, PartWriter parts);

        // Host: a scan met this row for the first time. The place to Touch rows it changed by coming.
        // Not called by a scan of all rows.
        void Found(ulong id)
        {
        }

        // Client: a new row, with all its parts.
        void Added(ulong id, RowParts parts);

        // Client: the changed parts of a row it has. When parts.IsWhole, parts not listed are gone too.
        void Changed(ulong id, RowParts parts);

        // Client: only for a row it has.
        void Removed(ulong id);

        // Client: after the removals and rows of one update. The removals come first.
        void Applied()
        {
        }
    }
}
