using Artmann.Net.LiteNet;
using Artmann.Net.Tests;

namespace Artmann.Net.Server.Tests
{
    // A server of the counter game over UDP on localhost, with a data folder and clients of its own.
    public abstract class ServerTestBase : FolderTestBase
    {
        protected const string Id = "counter";
        protected const string Password = "secret";
        private const int MaxFrames = 2000;

        private readonly List<ClientSession> _clients = new();
        protected CounterServer game;
        protected DedicatedServer server;
        protected ServerSetup setup;
        protected ServerLoop loop;
        protected ListLogger logger;

        [SetUp]
        public void MakeServer()
        {
            game = new CounterServer();
            logger = new ListLogger();
            setup = new ServerSetup
            {
                id = Id,
                commands = CounterServer.Commands,
                folder = folder,
                config = new ServerConfig { port = 0, password = Password },
                bans = BanFile.Load(folder),
                admins = AdminFile.Load(folder),
            };
            loop = new ServerLoop(game, new MainThread(), new SteppedClock(), logger);
            server = new DedicatedServer(game, setup, loop, logger);
        }

        [TearDown]
        public void RemoveServer()
        {
            foreach (var client in _clients)
            {
                client.Disconnect();
            }

            _clients.Clear();
            server.Channel.Close(AdminResult.Refused("The test ended."));
            server.StopListening();
            server.Dispose();
            loop.MainThread.Dispose();
        }

        protected ClientSession Join(string name = "Client")
        {
            var client = Connect(OpenLink(), name);
            Frames(() => client.State is NetClientState.Ready or NetClientState.Refused);
            Assert.That(client.State, Is.EqualTo(NetClientState.Ready), $"refusal: {client.Refusal}");
            Assert.That(client.LoadWorld(), Is.True);
            return client;
        }

        // Encrypted, as the server's players come. expectedServerKey: null takes any.
        protected SecureTransport OpenLink(byte[] expectedServerKey = null)
        {
            return SecureTransport.Client(OpenPlainLink(), expectedServerKey);
        }

        protected LiteNetConnector OpenPlainLink()
        {
            var connector = new LiteNetConnector(Id, extraMessageBytes: SecureTransport.Overhead);
            connector.Connect("127.0.0.1", server.Port);
            return connector;
        }

        protected ClientSession Connect(ITransport link, string name = "Client")
        {
            var client = new ClientSession(new CounterGame());
            client.Connect(link, new HelloMessage { protocol = NetProtocol.Version, name = name }, Password);
            _clients.Add(client);
            return client;
        }

        // Server frames, each followed by every client reading what arrived, until done.
        protected void Frames(Func<bool> done)
        {
            for (var i = 0; i < MaxFrames && !done(); i++)
            {
                loop.Frame();
                Thread.Sleep(1);
                foreach (var client in _clients)
                {
                    client.Update(0.01f);
                }
            }

            Assert.That(done(), Is.True, "timed out");
        }
    }
}
