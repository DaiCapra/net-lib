using System;
using MessagePack;
using MessagePack.Resolvers;

namespace Artmann.Net
{
    // Message framing: one kind byte, then the body. Bodies are MessagePack, except the game's own bytes
    // (an update, a game message), which go as they are.
    // The sessions make their own. A game can make one with its own options, for messages of its own kinds.
    [GeneratedMessagePackResolver]
    internal partial class NetResolver
    {
    }

    public class NetFrames
    {
        private readonly MessagePackSerializerOptions _options;

        // Client messages: no LZ4, so a declared size can't make the reader allocate more than the frame.
        private readonly MessagePackSerializerOptions _plainOptions;

        public NetFrames() : this(MessagePackSerializerOptions.Standard
            .WithResolver(CompositeResolver.Create(
                BuiltinResolver.Instance,
                NetResolver.Instance,
                DynamicGenericResolver.Instance))
            .WithCompression(MessagePackCompression.Lz4BlockArray))
        {
        }

        public NetFrames(MessagePackSerializerOptions options)
        {
            _options = options;
            _plainOptions = options
                .WithCompression(MessagePackCompression.None)
                .WithSecurity(MessagePackSecurity.UntrustedData);
        }

        public byte[] Encode<T>(NetMessageKind kind, T body) => Encode((byte)kind, body);

        public byte[] Encode<T>(byte kind, T body)
        {
            return Wrap(kind, MessagePackSerializer.Serialize(body, _options));
        }

        public byte[] EncodePlain<T>(NetMessageKind kind, T body) => EncodePlain((byte)kind, body);

        public byte[] EncodePlain<T>(byte kind, T body)
        {
            return Wrap(kind, MessagePackSerializer.Serialize(body, _plainOptions));
        }

        public byte[] Wrap(NetMessageKind kind, byte[] body) => Wrap((byte)kind, body);

        private static byte[] Wrap(byte kind, byte[] body)
        {
            var frame = new byte[body.Length + 1];
            frame[0] = kind;
            Buffer.BlockCopy(body, 0, frame, 1, body.Length);
            return frame;
        }

        public NetMessageKind KindOf(byte[] frame)
        {
            return frame.Length == 0 ? 0 : (NetMessageKind)frame[0];
        }

        public byte[] BodyOf(byte[] frame)
        {
            if (frame.Length == 0)
            {
                return Array.Empty<byte>();
            }

            var body = new byte[frame.Length - 1];
            Buffer.BlockCopy(frame, 1, body, 0, body.Length);
            return body;
        }

        public T Decode<T>(byte[] frame)
        {
            return MessagePackSerializer.Deserialize<T>(BodyOf(frame), _options);
        }

        public T DecodePlain<T>(byte[] frame)
        {
            return MessagePackSerializer.Deserialize<T>(BodyOf(frame), _plainOptions);
        }
    }
}
