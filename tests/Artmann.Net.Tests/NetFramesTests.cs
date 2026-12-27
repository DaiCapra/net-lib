using MessagePack;

namespace Artmann.Net.Tests
{
    public class NetFramesTests
    {
        private const int Limit = 10_000;

        [Test]
        public void Host_Message_Unpacks_Up_To_The_Limit()
        {
            var frames = new NetFrames(Limit);

            // The rest is the message's own few bytes.
            var fits = frames.Encode(NetMessageKind.Lobby, new LobbyMessage { state = new byte[Limit - 100] });
            var tooLarge = frames.Encode(NetMessageKind.Lobby, new LobbyMessage { state = new byte[Limit + 1] });

            Assert.That(frames.Decode<LobbyMessage>(fits).state, Has.Length.EqualTo(Limit - 100));
            Assert.That(tooLarge, Has.Length.LessThan(Limit));
            Assert.That(() => frames.Decode<LobbyMessage>(tooLarge), Throws.InstanceOf<MessagePackSerializationException>());
        }

        // Nothing is allocated for a size that is only declared.
        [Test]
        public void Declared_Size_Over_The_Default_Limit_Allocates_Nothing()
        {
            const int Declared = 1024 * 1024 * 1024;
            const byte ArrayOfTwo = 0x92;
            const byte ExtensionOfFive = 0xC7;
            const byte Lz4BlockArray = 98;
            const byte Int32 = 0xD2;
            const byte BytesOfOne = 0xC4;
            var frame = new byte[]
            {
                (byte)NetMessageKind.Lobby, ArrayOfTwo, ExtensionOfFive, 5, Lz4BlockArray,
                Int32, Declared >> 24, 0, 0, 0, BytesOfOne, 1, 0,
            };
            var frames = new NetFrames();
            var before = GC.GetAllocatedBytesForCurrentThread();

            Assert.That(() => frames.Decode<LobbyMessage>(frame), Throws.InstanceOf<MessagePackSerializationException>());

            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(Declared / 100));
        }
    }
}
