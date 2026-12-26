using System.Buffers;
using System.Text;

namespace Artmann.Net.Replication.Tests
{
    public static class Codec
    {
        public static void Write(string value, IBufferWriter<byte> into) => Encoding.UTF8.GetBytes(value, into);

        public static string Read(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
    }
}
