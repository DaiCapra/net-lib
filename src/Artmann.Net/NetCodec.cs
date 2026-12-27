using System.Buffers;
using MessagePack;
using MessagePack.Resolvers;

namespace Artmann.Net
{
    // The library's own codec. A public type goes as its public fields and properties, under their names, with
    // nothing to declare; a record goes as its parameters. What the sessions use when they are given no other.
    public sealed class NetCodec : INetCodec
    {
        // For the game's own state, and what a client reads from its host. Nesting has MessagePack's limit (500
        // levels) here too: bytes nested deeper throw, before they could overflow the stack.
        public static readonly NetCodec Default = new(MessagePackSecurity.TrustedData);

        // For what a client sent: maps keyed for the worst case can't slow the reader down.
        // The maps it reads stay slower than Default's, so it is not for a world. The host's session reads
        // commands and messages with it.
        public static readonly NetCodec Untrusted = new(MessagePackSecurity.UntrustedData);

        private readonly MessagePackSerializerOptions _options;

        private NetCodec(MessagePackSecurity security)
        {
            _options = MessagePackSerializerOptions.Standard
                .WithResolver(ContractlessStandardResolver.Instance)
                .WithSecurity(security);
        }

        public void Write<T>(T value, IBufferWriter<byte> into)
        {
            MessagePackSerializer.Serialize(into, value, _options);
        }

        public byte[] Write<T>(T value)
        {
            return MessagePackSerializer.Serialize(value, _options);
        }

        // Copied: the reader takes no span.
        public T Read<T>(ReadOnlySpan<byte> bytes)
        {
            return Read<T>(bytes.ToArray());
        }

        public T Read<T>(byte[] bytes)
        {
            return MessagePackSerializer.Deserialize<T>(bytes, _options);
        }
    }
}
