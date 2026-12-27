using System.Buffers;
using System.Text.Json;

namespace Artmann.Net.Tests
{
    // Commands, replies and messages sent as one of the game's types, each to the handler given for its type.
    public class TypedTests : SessionTestBase, ILogger
    {
        private readonly List<string> _lines = new();
        private readonly List<string> _heard = new();

        protected override ILogger Logger => this;

        [SetUp]
        public void Clear()
        {
            _lines.Clear();
            _heard.Clear();
        }

        [Test]
        public void Command_Reaches_The_Handler_Of_Its_Type()
        {
            // No round is due: the reply alone sends the update.
            host.sendInterval = Never;
            host.OnCommand<Add>((playerId, add) =>
            {
                game.value += add.Amount;
                _heard.Add($"add {add.Amount} from {playerId}");
            });
            host.OnCommand<Reset>((_, _) => _heard.Add("reset"));
            var client = Join();
            client.game.log.Clear();

            client.session.Send(new Add(5));
            Frame();

            Assert.That(_heard, Is.EqualTo(new[] { "add 5 from 1" }));
            Assert.That(client.game.log, Is.EqualTo(new[] { "update 5" }), "its reply is not the game's to read");
            Assert.That(game.log, Is.Empty);
        }

        [Test]
        public void Reply_Goes_To_Whoever_Sent_After_The_Update_With_Its_Result()
        {
            host.OnCommand<Add, Total>((_, add) => new Total { value = game.value += add.Amount });
            var client = Join();

            client.session.Send(new Add(5), (Total total) => _heard.Add($"total {total.value} at {client.game.value}"));
            Frame();
            client.session.Send(new Add(2), (Total total) => _heard.Add($"total {total.value} at {client.game.value}"));
            Frame();

            Assert.That(_heard, Is.EqualTo(new[] { "total 5 at 5", "total 7 at 7" }));
            Assert.That(client.session.LastRoundTripMs, Is.GreaterThan(0f));
        }

        [Test]
        public void Each_Reply_Goes_To_Its_Own_Command()
        {
            host.OnCommand<Add, Total>((_, add) => new Total { value = add.Amount });
            var client = Join();

            client.session.Send(new Add(1), (Total total) => _heard.Add($"first {total.value}"));
            client.session.Send(new Add(2));
            client.session.Send(new Add(3), (Total total) => _heard.Add($"third {total.value}"));
            Frame();

            Assert.That(_heard, Is.EqualTo(new[] { "first 1", "third 3" }));
        }

        [Test]
        public void Commands_As_Types_And_As_Bytes_Go_Side_By_Side()
        {
            host.OnCommand<Add>((_, add) => game.value += add.Amount);
            var client = Join();
            client.game.log.Clear();

            client.session.Send(new Add(5));
            client.session.Send(7, new byte[] { 2 });
            Frame();

            Assert.That(game.log, Is.EqualTo(new[] { "command 1" }));
            Assert.That(client.game.log, Is.EqualTo(new[] { "update 7", "reply 7" }));
        }

        [Test]
        public void Command_Of_A_Type_Without_A_Handler_Closes_Only_That_Player()
        {
            var bad = Join();
            var good = Join();

            bad.session.Send(new Add(1));
            Frames(2);

            Assert.That(bad.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(good.session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(_lines.Single(), Does.StartWith("Warn Closed a peer").And.Contains($"a command '{typeof(Add)}'"));
        }

        [Test]
        public void Handler_That_Throws_Closes_Only_That_Player()
        {
            host.OnCommand<Add>((_, _) => throw new InvalidOperationException("No such thing."));
            var bad = Join();
            var good = Join();

            bad.session.Send(new Add(1));
            Frames(2);

            Assert.That(bad.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(good.session.State, Is.EqualTo(NetClientState.Joined));
        }

        // The name says Add, the bytes don't.
        [Test]
        public void Command_That_Is_Not_Its_Type_Closes_The_Player()
        {
            host.OnCommand<Add>((_, add) => game.value += add.Amount);
            var link = OpenLink();
            Frame();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Bare")));
            Frames(2);
            Assert.That(host.Players.Count, Is.EqualTo(2));

            link.Send(frames.EncodePlain(NetMessageKind.Command, new CommandMessage { request = 1, bytes = new byte[] { 0xC1 }, type = typeof(Add).ToString() }));
            Frames(2);

            Assert.That(link.IsConnected, Is.False);
            Assert.That(game.value, Is.EqualTo(0));
        }

        [Test]
        public void Stop_Inside_A_Handler_Ends_The_Session()
        {
            host.OnCommand<Add>((_, _) => host.Stop());
            var client = Join();

            client.session.Send(new Add(1));
            Frames(2);

            Assert.That(host.IsListening, Is.False);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        [Test]
        public void Messages_Go_Both_Ways()
        {
            host.OnMessage<Chat>((playerId, chat) => _heard.Add($"host from {playerId}: {chat.text}"));
            var first = Join();
            var second = Join();
            first.session.OnMessage<Chat>(chat => _heard.Add($"first: {chat.text}"));
            second.session.OnMessage<Chat>(chat => _heard.Add($"second: {chat.text}"));
            first.game.log.Clear();

            host.Send(first.session.PlayerId, new Chat { text = "one" });
            host.SendAll(new Chat { text = "all" });
            second.session.SendMessage(new Chat { text = "up" });
            Frame();

            Assert.That(_heard, Is.EqualTo(new[] { "host from 2: up", "first: one", "first: all", "second: all" }));
            Assert.That(game.log.Concat(first.game.log), Is.Empty, "none came as the game's own bytes");
        }

        [Test]
        public void Message_Sent_With_The_World_Waits_For_It()
        {
            host.WorldSent += playerId => host.Send(playerId, new Chat { text = "welcome" });
            var client = Connect();
            client.session.OnMessage<Chat>(chat => _heard.Add($"{chat.text} at {client.session.State}"));
            FramesUntil(() => client.session.State == NetClientState.Ready);
            Frame();
            Assert.That(_heard, Is.Empty);

            Assert.That(client.session.LoadWorld(), Is.True);

            Assert.That(_heard, Is.EqualTo(new[] { "welcome at Joined" }));
        }

        [Test]
        public void Message_Of_A_Type_Without_A_Handler_Closes_The_Player()
        {
            var bad = Join();
            var good = Join();

            bad.session.SendMessage(new Chat { text = "up" });
            Frames(2);

            Assert.That(bad.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(good.session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(_lines.Single(), Does.StartWith("Warn Closed a peer").And.Contains($"a message '{typeof(Chat)}'"));
        }

        [Test]
        public void Host_Message_Of_A_Type_Without_A_Handler_Ends_The_Session()
        {
            var deaf = Join();
            var other = Join();
            other.session.OnMessage<Chat>(chat => _heard.Add(chat.text));

            host.SendAll(new Chat { text = "all" });
            Frame();

            Assert.That(deaf.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(other.session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(_heard, Is.EqualTo(new[] { "all" }));
        }

        [Test]
        public void Nothing_Is_Sent_Before_Joining()
        {
            host.OnCommand<Add>((_, add) => game.value += add.Amount);
            host.OnMessage<Chat>((_, chat) => _heard.Add(chat.text));
            var client = Connect();

            client.session.Send(new Add(5));
            client.session.SendMessage(new Chat { text = "early" });
            FramesUntil(() => client.session.State == NetClientState.Ready);
            Assert.That(client.session.LoadWorld(), Is.True);
            Frames(2);

            Assert.That(game.value, Is.EqualTo(0));
            Assert.That(_heard, Is.Empty);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        // A later handler for the same type takes its place.
        [Test]
        public void Second_Handler_For_A_Type_Replaces_The_First()
        {
            host.OnCommand<Add>((_, _) => _heard.Add("first"));
            host.OnCommand<Add, Total>((_, _) =>
            {
                _heard.Add("second");
                return new Total();
            });
            var client = Join();

            client.session.Send(new Add(1));
            Frame();

            Assert.That(_heard, Is.EqualTo(new[] { "second" }));
        }

        [Test]
        public void Sessions_Take_Another_Codec()
        {
            var codec = new JsonCodec();
            var jsonHost = new HostSession(game, codec: codec) { sendInterval = 0f };
            var jsonListener = new LoopbackListener();
            jsonHost.Listen(jsonListener, new NetHostSettings());
            jsonHost.OnCommand<Add, Total>((_, add) => new Total { value = add.Amount });
            jsonHost.OnMessage<Chat>((_, chat) => _heard.Add($"host: {chat.text}"));
            var client = new ClientSession(new CounterGame(), codec: codec);
            client.OnMessage<Chat>(chat => _heard.Add($"client: {chat.text}"));
            client.Connect(jsonListener.Connect(), "Json");
            for (var i = 0; i < 10 && client.State != NetClientState.Ready; i++)
            {
                jsonHost.Update(0f);
                client.Update(0f);
            }

            Assert.That(client.LoadWorld(), Is.True);
            var before = codec.calls;

            client.Send(new Add(4), (Total total) => _heard.Add($"total {total.value}"));
            client.SendMessage(new Chat { text = "up" });
            jsonHost.SendAll(new Chat { text = "down" });
            jsonHost.Update(0f);
            client.Update(0f);

            Assert.That(_heard, Is.EqualTo(new[] { "host: up", "client: down", "total 4" }));
            Assert.That(codec.calls - before, Is.EqualTo(8), "each of the four written and read once");
            jsonHost.Stop();
        }

        public void Log(LogLevel level, string message)
        {
            _lines.Add($"{level} {message}");
        }

        public record Add(int Amount);

        public record Reset;

        public class Total
        {
            public int value;
        }

        public class Chat
        {
            public string text;
        }

        private class JsonCodec : INetCodec
        {
            private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

            public int calls;

            public void Write<T>(T value, IBufferWriter<byte> into)
            {
                calls++;
                using var writer = new Utf8JsonWriter(into);
                JsonSerializer.Serialize(writer, value, Options);
            }

            public T Read<T>(ReadOnlySpan<byte> bytes)
            {
                calls++;
                return JsonSerializer.Deserialize<T>(bytes, Options);
            }
        }
    }
}
