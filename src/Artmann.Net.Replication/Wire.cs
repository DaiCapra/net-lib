using System.Buffers;

namespace Artmann.Net.Replication
{
    internal static class Wire
    {
        private const int MaxVarintBytes = 10;

        // Seven bits a byte, low ones first.
        public static void WriteVarint(IBufferWriter<byte> into, ulong value)
        {
            var span = into.GetSpan(MaxVarintBytes);
            var count = 0;
            while (value >= 0x80)
            {
                span[count++] = (byte)(value | 0x80);
                value >>= 7;
            }

            span[count++] = (byte)value;
            into.Advance(count);
        }

        // The length, then the bytes.
        public static void WriteBlock(IBufferWriter<byte> into, ReadOnlySpan<byte> bytes)
        {
            WriteVarint(into, (ulong)bytes.Length);
            into.Write(bytes);
        }
    }
}
