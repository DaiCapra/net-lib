using System.Buffers;
using MessagePack;

namespace Artmann.Net.Tests
{
    public class NetCodecTests
    {
        private static readonly INetCodec Codec = NetCodec.Default;

        [Test]
        public void Class_Goes_As_Its_Public_Fields_And_Properties()
        {
            var town = new Town
            {
                name = "Home",
                Size = 3,
                houses = new List<House> { new() { rooms = 2 }, new() { rooms = 5 } },
                stock = new Dictionary<ulong, string> { [7] = "wood" },
            };

            var read = Codec.Read<Town>(Codec.Write(town));

            Assert.That(read.name, Is.EqualTo("Home"));
            Assert.That(read.Size, Is.EqualTo(3));
            Assert.That(read.houses.Select(house => house.rooms), Is.EqualTo(new[] { 2, 5 }));
            Assert.That(read.stock[7], Is.EqualTo("wood"));
        }

        [Test]
        public void Record_Goes_As_Its_Parameters()
        {
            var read = Codec.Read<Move>(Codec.Write(new Move(4, "north")));

            Assert.That(read, Is.EqualTo(new Move(4, "north")));
        }

        [Test]
        public void Plain_Values_Go_As_They_Are()
        {
            Assert.That(Codec.Read<int>(Codec.Write(12)), Is.EqualTo(12));
            Assert.That(Codec.Read<string>(Codec.Write("text")), Is.EqualTo("text"));
            Assert.That(Codec.Read<bool>(Codec.Write(true)), Is.True);
            Assert.That(Codec.Read<Town>(Codec.Write<Town>(null)), Is.Null);
        }

        // Smaller: no names go with it.
        [Test]
        public void Type_Marked_For_MessagePack_Goes_As_It_Says()
        {
            var marked = Codec.Write(new MarkedHouse { rooms = 2 });
            var unmarked = Codec.Write(new House { rooms = 2 });

            Assert.That(Codec.Read<MarkedHouse>(marked).rooms, Is.EqualTo(2));
            Assert.That(marked.Length, Is.LessThan(unmarked.Length));
        }

        [Test]
        public void Buffer_And_Span_Give_The_Same_As_Arrays()
        {
            var move = new Move(4, "north");
            var into = new ArrayBufferWriter<byte>();

            Codec.Write(move, into);

            Assert.That(into.WrittenSpan.ToArray(), Is.EqualTo(Codec.Write(move)));
            Assert.That(Codec.Read<Move>(into.WrittenSpan), Is.EqualTo(move));
        }

        [Test]
        public void Untrusted_Reads_What_Default_Wrote()
        {
            var bytes = NetCodec.Default.Write(new Town { name = "Home", stock = new Dictionary<ulong, string> { [7] = "wood" } });

            var read = NetCodec.Untrusted.Read<Town>(bytes);

            Assert.That(read.name, Is.EqualTo("Home"));
            Assert.That(read.stock[7], Is.EqualTo("wood"));
        }

        // A world read with Default keeps the maps' own speed.
        [Test]
        public void Default_Leaves_A_Map_Its_Own_Comparer()
        {
            var bytes = Codec.Write(new Town { stock = new Dictionary<ulong, string> { [7] = "wood" } });

            Assert.That(NetCodec.Default.Read<Town>(bytes).stock.Comparer, Is.SameAs(EqualityComparer<ulong>.Default));
            Assert.That(NetCodec.Untrusted.Read<Town>(bytes).stock.Comparer, Is.Not.SameAs(EqualityComparer<ulong>.Default));
        }

        [Test]
        public void Bytes_That_Are_No_Such_Type_Throw()
        {
            Assert.That(() => Codec.Read<Move>(Array.Empty<byte>()), Throws.Exception);
            Assert.That(() => Codec.Read<Move>(Codec.Write("text")), Throws.Exception);
        }

        // 600 levels fit the stack also without a limit, so a codec that lost its limit fails here and no more.
        [Test]
        public void Bytes_Nested_Too_Deep_Throw()
        {
            foreach (var codec in new[] { NetCodec.Default, NetCodec.Untrusted })
            {
                Assert.That(codec.Read<NestedBytes.Node>(NestedBytes.Nodes(400)), Is.Not.Null);
                Assert.That(() => codec.Read<NestedBytes.Node>(NestedBytes.Nodes(600)), Throws.InstanceOf<MessagePackSerializationException>());
                Assert.That(() => codec.Read<object>(NestedBytes.Arrays(600)), Throws.InstanceOf<MessagePackSerializationException>());
            }
        }

        // The defaults of INetCodec, for a codec that writes only the two it must.
        [Test]
        public void Codec_Without_Array_Forms_Gets_Them()
        {
            INetCodec codec = new BufferOnlyCodec();

            Assert.That(codec.Read<Move>(codec.Write(new Move(4, "north"))), Is.EqualTo(new Move(4, "north")));
        }

        public record Move(int Steps, string Direction);

        public class Town
        {
            public string name;
            public List<House> houses;
            public Dictionary<ulong, string> stock;

            public int Size { get; set; }
        }

        public class House
        {
            public int rooms;
        }

        [MessagePackObject]
        public class MarkedHouse
        {
            [Key(0)] public int rooms;
        }

        private class BufferOnlyCodec : INetCodec
        {
            public void Write<T>(T value, IBufferWriter<byte> into) => NetCodec.Default.Write(value, into);

            public T Read<T>(ReadOnlySpan<byte> bytes) => NetCodec.Default.Read<T>(bytes);
        }
    }
}
