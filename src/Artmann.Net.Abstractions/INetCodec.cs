using System.Buffers;

namespace Artmann.Net
{
    // Turns the game's own types into bytes and back. The sessions use one for the commands, replies and messages
    // sent as a type, and a Replicator for the items and values declared without a write and a read of their own.
    // The game can use the same one for its world. Artmann.Net has one (NetCodec).
    public interface INetCodec
    {
        void Write<T>(T value, IBufferWriter<byte> into);

        T Read<T>(ReadOnlySpan<byte> bytes);

        // The same with arrays. A codec that can do these without a copy has its own.
        byte[] Write<T>(T value)
        {
            var bytes = new ArrayBufferWriter<byte>();
            Write(value, bytes);
            return bytes.WrittenSpan.ToArray();
        }

        T Read<T>(byte[] bytes)
        {
            return Read<T>(new ReadOnlySpan<byte>(bytes));
        }
    }
}
