namespace Artmann.Net.Tests
{
    // The readme's first example: a game that gives only its world, and takes its command as a type.
    public class CounterExampleTests
    {
        [Test]
        public void Command_Changes_The_Counter_On_Both_Sides()
        {
            var game = new HostGame();
            var host = new HostSession(game);
            host.OnCommand<AddCommand>((playerId, add) => game.world.Counter += add.Amount);
            var listener = new LoopbackListener();
            host.Listen(listener, new NetHostSettings { hostName = "Alice" });

            var clientGame = new ClientGame();
            var client = new ClientSession(clientGame);
            client.Connect(listener.Connect(), name: "Bob");
            for (var i = 0; i < 10 && client.State != NetClientState.Ready; i++)
            {
                host.Update(1f);
                client.Update(1f);
            }

            Assert.That(client.LoadWorld(), Is.True);
            Assert.That(host.Players.Select(player => player.name), Is.EqualTo(new[] { "Alice", "Bob" }));

            client.Send(new AddCommand(5));
            host.Update(1f);
            client.Update(1f);

            Assert.That(game.world.Counter, Is.EqualTo(5));
            Assert.That(clientGame.world.Counter, Is.EqualTo(5));
        }

        // What it doesn't take, as the game's own bytes, is dropped.
        [Test]
        public void Game_Without_Handlers_For_Bytes_Ignores_Them()
        {
            var host = new HostSession(new HostGame());
            var listener = new LoopbackListener();
            host.Listen(listener, new NetHostSettings());
            var client = new ClientSession(new ClientGame());
            client.Connect(listener.Connect(), "Bob", color: "#ff8800");
            for (var i = 0; i < 10 && client.State != NetClientState.Ready; i++)
            {
                host.Update(1f);
                client.Update(1f);
            }

            Assert.That(client.LoadWorld(), Is.True);

            client.Send(1, new byte[] { 5 });
            client.SendMessage(new byte[] { 5 });
            host.Reply(client.PlayerId, 9, new byte[] { 5 });
            host.SendAll(new byte[] { 5 });
            host.Update(1f);
            client.Update(1f);

            Assert.That(client.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(host.Players[1].color, Is.EqualTo("#ff8800"));
        }

        public class World
        {
            public int Counter;
        }

        public record AddCommand(int Amount);

        public class HostGame : INetHostGame
        {
            public World world = new();

            public string Version => "1.0";

            public byte[] Fingerprint() => new byte[] { 1 };

            public byte[] WriteSnapshot(int playerId) => NetCodec.Default.Write(world);

            public byte[] WriteUpdate(int playerId) => NetCodec.Default.Write(world);
        }

        public class ClientGame : INetClientGame
        {
            public World world = new();

            public byte[] Fingerprint() => new byte[] { 1 };

            public bool OnSnapshot(byte[] snapshot)
            {
                world = NetCodec.Default.Read<World>(snapshot);
                return true;
            }

            public bool OnUpdate(byte[] update)
            {
                world = NetCodec.Default.Read<World>(update);
                return true;
            }
        }
    }
}
