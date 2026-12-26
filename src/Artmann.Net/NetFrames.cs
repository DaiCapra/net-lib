using System;
using MessagePack;
using MessagePack.Resolvers;

namespace Artmann.Net
{
    [GeneratedMessagePackResolver]
    internal partial class NetResolver
    {
    }

    // The session's messages: one kind byte, then the body. Bodies are MessagePack, except the game's own
    // bytes (an update, a game message), which go as they are.
    public class NetFrames
    {
        private readonly MessagePackSerializerOptions _options = MessagePackSerializerOptions.Standard
            .WithResolver(CompositeResolver.Create(
                BuiltinResolver.Instance,
                NetResolver.Instance,
                DynamicGenericResolver.Instance))
            .WithCompression(MessagePackCompression.Lz4BlockArray);

        // Client messages: no LZ4, so a declared size can't make the reader allocate more than the frame.
        private readonly MessagePackSerializerOptions _plainOptions;

        public NetFrames()
        {
            _plainOptions = _options
                .WithCompression(MessagePackCompression.None)
                .WithSecurity(MessagePackSecurity.UntrustedData);
        }

        public byte[] Encode<T>(NetMessageKind kind, T body)
        {
            return Wrap(kind, MessagePackSerializer.Serialize(body, _options));
        }

        public byte[] EncodePlain<T>(NetMessageKind kind, T body)
        {
            return Wrap(kind, MessagePackSerializer.Serialize(body, _plainOptions));
        }

        public byte[] Wrap(NetMessageKind kind, byte[] body)
        {
            var frame = new byte[body.Length + 1];
            frame[0] = (byte)kind;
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
