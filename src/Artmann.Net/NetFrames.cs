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
        private readonly MessagePackSerializerOptions _options;

        // Client messages: no LZ4, so a declared size can't make the reader allocate more than the frame.
        private readonly MessagePackSerializerOptions _plainOptions;

        // maxHostMessageBytes: the most a host message may hold once decompressed (NetLimits.maxHostMessageBytes).
        // The link's limit counts it compressed, so a small one could still declare gigabytes.
        public NetFrames(int maxHostMessageBytes = NetProtocol.MaxHostMessageBytes)
        {
            _options = MessagePackSerializerOptions.Standard
                .WithResolver(CompositeResolver.Create(
                    BuiltinResolver.Instance,
                    NetResolver.Instance,
                    DynamicGenericResolver.Instance))
                .WithCompression(MessagePackCompression.Lz4BlockArray)
                .WithSecurity(MessagePackSecurity.TrustedData.WithMaximumDecompressedSize(maxHostMessageBytes));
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
            return frame.Length == 0 ? frame : frame[1..];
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
