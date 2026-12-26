namespace Artmann.Net.Replication
{
    // One client's place in the changes.
    internal class Reader
    {
        // Changes up to here are written or didn't concern it.
        public ulong since;

        // Where its last update ended, which is where the next one says it starts. Behind since when
        // there was nothing to send.
        public ulong sent;
    }
}
