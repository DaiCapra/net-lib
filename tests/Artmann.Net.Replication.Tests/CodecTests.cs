namespace Artmann.Net.Replication.Tests
{
    // Items, values and messages declared without a write and a read of their own go through the replicator's codec.
    public class CodecTests
    {
        private CodecGame _host;
        private CodecGame _client;

        [SetUp]
        public void Join()
        {
            _host = new CodecGame();
            _client = new CodecGame();
            _client.replicator.Start(_host.replicator.Join(1));
        }

        [Test]
        public void Items_A_Value_And_A_Message_Reach_The_Client()
        {
            _host.items[1] = new Item("sword", 3);
            _host.items[2] = new Item("bow", 1);
            _host.weather = "rain";
            _host.chat.Send(new Line("Ann", "hello"));

            Round();

            Assert.That(_client.items, Is.EquivalentTo(_host.items));
            Assert.That(_client.weather, Is.EqualTo("rain"));
            Assert.That(_client.lines, Is.EqualTo(new[] { new Line("Ann", "hello") }));
        }

        [Test]
        public void Only_What_Changed_Goes_Again()
        {
            _host.items[1] = new Item("sword", 3);
            _host.items[2] = new Item("bow", 1);
            Round();
            Assert.That(Round(), Is.Null);

            _host.items[2] = new Item("bow", 2);
            _host.items.Remove(1);
            var update = Round();

            Assert.That(Replicator.PartsOf(update).Select(part => part.Name), Is.EqualTo(new[] { "items" }));
            Assert.That(_client.items, Is.EquivalentTo(new Dictionary<ulong, Item> { [2] = new("bow", 2) }));
        }

        // The hash says whether the item changed, so the codec writes it only then.
        [Test]
        public void Hash_Saves_The_Codec_The_Writes()
        {
            var codec = new JsonCodec();
            var items = new Dictionary<ulong, Item> { [1] = new("sword", 3) };
            var replicator = new Replicator(codec: codec);
            replicator.AddMap("items", () => items, hash: item => (ulong)item.Count);
            replicator.Join(1);
            var writes = codec.writes;

            replicator.Scan();
            Assert.That(replicator.Write(1), Is.Null);
            Assert.That(codec.writes, Is.EqualTo(writes));

            items[1] = new Item("sword", 4);
            replicator.Scan();
            Assert.That(replicator.Write(1), Is.Not.Null);
            Assert.That(codec.writes, Is.EqualTo(writes + 1));
        }

        [Test]
        public void Declaring_Without_A_Codec_Is_Refused()
        {
            var replicator = new Replicator();
            var items = new Dictionary<ulong, Item>();

            Assert.That(() => replicator.AddMap("items", () => items), Throws.InvalidOperationException.With.Message.Contains("'items'"));
            Assert.That(() => replicator.AddValue("weather", () => "sun", _ => { }), Throws.InvalidOperationException);
            Assert.That(() => replicator.AddChannel<Line>("chat"), Throws.InvalidOperationException);
        }

        private byte[] Round()
        {
            _host.replicator.Scan();
            var update = _host.replicator.Write(1);
            if (update != null)
            {
                Assert.That(_client.replicator.Apply(update), Is.True, string.Join("\n", _client.log.errors));
            }

            return update;
        }

        public record Item(string Name, int Count);

        public record Line(string From, string Text);

        // Declared the same way on the host and its client.
        private class CodecGame
        {
            public readonly TestLog log = new();
            public readonly Replicator replicator;
            public readonly Dictionary<ulong, Item> items = new();
            public readonly Channel<Line> chat;
            public readonly List<Line> lines = new();
            public string weather = "sun";

            public CodecGame()
            {
                replicator = new Replicator(log, new JsonCodec());
                replicator.AddMap("items", () => items);
                replicator.AddValue("weather", () => weather, value => weather = value);
                chat = replicator.AddChannel<Line>("chat");
                chat.Received = lines.Add;
            }
        }
    }
}
