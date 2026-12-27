namespace Artmann.Net.Replication
{
    // What a ComparedTable last saw of one row.
    internal class RowStamp
    {
        public ulong version;

        // The last scan that compared the row, by ComparedTable's own count.
        public ulong scanned;

        // The row was sent with other content than the last scan saw, or its compare threw, so the next
        // one counts every part as changed. Else a part that goes back to what the scan saw would never
        // be sent again.
        public bool stale;

        // Most rows have one part.
        public PartStamp[] parts = new PartStamp[1];
        public int count;
    }

    internal struct PartStamp
    {
        public string name;
        public ulong hash;

        // 0: no scan has seen it yet.
        public ulong version;

        // Kept after the part is gone, until every reader has passed that.
        public bool gone;
        public bool seen;

        // Where PartWriter keeps the bytes it wrote for the first reader.
        public int keptRound;
        public ulong keptHash;
        public int keptStart;
        public int keptLength;
    }
}
