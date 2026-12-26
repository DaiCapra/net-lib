namespace Artmann.Net.Replication
{
    // FNV-1a, 64 bits.
    internal static class Hasher
    {
        private const ulong Offset = 14695981039346656037;
        private const ulong Prime = 1099511628211;

        public static ulong Hash(ReadOnlySpan<byte> bytes)
        {
            var hash = Offset;
            foreach (var value in bytes)
            {
                hash = (hash ^ value) * Prime;
            }

            return hash;
        }
    }
}
