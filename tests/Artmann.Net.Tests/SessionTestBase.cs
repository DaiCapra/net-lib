namespace Artmann.Net.Tests
{
    // A host session on a counter game, and the clients that join it.
    public abstract class SessionTestBase
    {
        protected const float Never = 1000f;

        protected CounterGame game;
        protected HostSession host;
        protected INetListener listener;
        protected readonly NetFrames frames = new();

        private readonly List<Client> _clients = new();

        protected virtual string Password => null;
        protected virtual string AdminPassword => "";
        protected virtual INetAdmin Admin => null;

        // The host's.
        protected virtual ILogger Logger => null;

        [SetUp]
        public void Listen()
        {
            _clients.Clear();
            game = new CounterGame();
            host = new HostSession(game, Logger) { sendInterval = 0f };
            game.host = host;
            Listen(new NetLimits());
        }

        protected void Listen(NetLimits limits)
        {
            listener = StartListener();
            host.Listen(listener, new NetHostSettings
            {
                hostName = "Host", maxPlayers = 8, password = Password, limits = limits, admin = Admin, adminPassword = AdminPassword,
            });
        }

        [TearDown]
        public void Stop()
        {
            foreach (var client in _clients)
            {
                client.session.Disconnect();
            }

            host.Stop();
        }

        protected virtual INetListener StartListener()
        {
            return new LoopbackListener();
        }

        protected virtual ITransport OpenLink()
        {
            return ((LoopbackListener)listener).Connect();
        }

        // Real sockets need wall time between frames; loopback doesn't.
        protected virtual void WaitForNetwork()
        {
        }

        protected Client Connect(byte fingerprint = 1, string password = null, NetLimits limits = null)
        {
            var clientGame = new CounterGame { fingerprint = new[] { fingerprint } };
            var client = new Client { game = clientGame, session = new ClientSession(clientGame, null, limits) };
            client.session.Connect(OpenLink(), new HelloMessage { protocol = NetProtocol.Version, name = "Client" }, password ?? Password ?? "");
            _clients.Add(client);
            return client;
        }

        protected Client Join()
        {
            var client = Connect();
            FramesUntil(() => client.session.State == NetClientState.Ready);
            Assert.That(client.session.LoadWorld(), Is.True);
            return client;
        }

        protected void FramesUntil(Func<bool> done, int maxFrames = 500)
        {
            for (var i = 0; i < maxFrames && !done(); i++)
            {
                Frame();
            }
        }

        protected void Frames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Frame();
            }
        }

        // The host's frame, then every client's.
        protected void Frame(float seconds = 0f)
        {
            game.StartFrame();
            host.Receive(seconds);
            host.Update(seconds);
            WaitForNetwork();
            foreach (var client in _clients)
            {
                client.session.Update(seconds);
            }
        }

        // A hello as ClientSession sends it, for tests that talk to the host on a bare link.
        protected HelloMessage Hello(string name, byte[] proof = null)
        {
            return new HelloMessage { protocol = NetProtocol.Version, name = name, proof = proof, fingerprint = game.Fingerprint() };
        }

        // The frames of this kind waiting on the link; the others are dropped.
        protected List<byte[]> Received(ITransport link, NetMessageKind kind)
        {
            var received = new List<byte[]>();
            while (link.TryReceive(out var frame))
            {
                if (frames.KindOf(frame) == kind)
                {
                    received.Add(frame);
                }
            }

            return received;
        }

        protected class Client
        {
            public CounterGame game;
            public ClientSession session;
        }
    }
}
