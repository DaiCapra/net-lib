using System.Buffers;
using System.Text.Json;

namespace Artmann.Net.Replication.Tests
{
    // A game's own codec: the replicator takes any.
    public class JsonCodec : INetCodec
    {
        public int writes;

        public void Write<T>(T value, IBufferWriter<byte> into)
        {
            writes++;
            using var writer = new Utf8JsonWriter(into);
            JsonSerializer.Serialize(writer, value);
        }

        public T Read<T>(ReadOnlySpan<byte> bytes)
        {
            return JsonSerializer.Deserialize<T>(bytes);
        }
    }
}
