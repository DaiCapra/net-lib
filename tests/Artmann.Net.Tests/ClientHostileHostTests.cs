namespace Artmann.Net.Tests
{
    // A host that sends what the real one never does, and a game that fails in the middle of it: the session ends,
    // and nothing throws out of Update.
    public class ClientHostileHostTests : ILogger
    {
        // Over what a codec reads (500), and few enough to fit the stack of a reader without a limit.
        private const int TooDeep = 600;

        private const float LongSilence = 5f;

        private readonly NetFrames _frames = new();
        private readonly List<string> _errors = new();
        private CounterGame _game;
        private ClientSession _session;
        private LoopbackTransport _host;
        private bool _isLost;

        [SetUp]
        public void Connect()
        {
            _errors.Clear();
            _game = new CounterGame();
            Connect(new ClientSession(_game, this));
        }

        [Test]
        public void Honest_Order_Joins()
        {
            Join();

            Assert.That(_session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(_session.PlayerId, Is.EqualTo(1));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public void Lobby_That_Starts_And_A_Rejoin_On_A_New_Link_Join()
        {
            SendWelcome(inLobby: true);
            _session.Update(0f);
            Assert.That(_session.State, Is.EqualTo(NetClientState.Lobby));
            SendWorld();
            _session.Update(0f);
            Assert.That(_session.LoadWorld(), Is.True);

            Connect(_session);
            Join();

            Assert.That(_session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(_errors, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Second_Welcome_While_Joined_Ends_The_Session(bool inLobby)
        {
            Join();

            SendWelcome(inLobby);
            _session.Update(0f);

            AssertEnded();
            Assert.That(_isLost, Is.True);
        }

        [Test]
        public void Second_Welcome_In_The_Lobby_Ends_The_Session()
        {
            SendWelcome(inLobby: true);
            SendWelcome(inLobby: true);

            _session.Update(0f);

            AssertEnded();
        }

        [Test]
        public void World_Before_The_Welcome_Ends_The_Session()
        {
            var isReady = false;
            _session.WorldReady += () => isReady = true;
            SendWorld();

            _session.Update(0f);

            AssertEnded();
            Assert.That(isReady, Is.False);
        }

        [Test]
        public void Second_World_Ends_The_Session()
        {
            Join();

            SendWorld();
            _session.Update(0f);

            AssertEnded();
        }

        // Held while the first one waits to be loaded.
        [Test]
        public void Second_World_Behind_The_First_Ends_The_Session()
        {
            SendWelcome();
            SendWorld();
            SendWorld();
            _session.Update(0f);

            Assert.That(_session.LoadWorld(), Is.False);

            AssertEnded();
        }

        [Test]
        public void Null_Player_In_The_Welcome_Ends_The_Session()
        {
            var changes = 0;
            _session.PlayersChanged += () => changes++;
            Send(NetMessageKind.Welcome, new WelcomeMessage { playerId = 1, players = new List<NetPlayer> { null } });

            _session.Update(0f);

            AssertEnded();
            Assert.That(changes, Is.Zero);
        }

        [Test]
        public void Null_Player_In_The_Players_Ends_The_Session()
        {
            Join();
            var changes = 0;
            _session.PlayersChanged += () => changes++;
            Send(NetMessageKind.Players, new PlayersMessage { players = new List<NetPlayer> { new() { id = 1 }, null } });

            _session.Update(0f);

            AssertEnded();
            Assert.That(changes, Is.Zero);
            Assert.That(_session.Players, Has.None.Null);
        }

        [Test]
        public void Message_Nested_Too_Deep_Ends_The_Session()
        {
            var heard = 0;
            _session.OnMessage<NestedBytes.Node>(_ => heard++);
            Join();
            Send(NetMessageKind.Typed, new TypedMessage { type = typeof(NestedBytes.Node).ToString(), bytes = NestedBytes.Nodes(TooDeep) });

            _session.Update(0f);

            AssertEnded();
            Assert.That(heard, Is.Zero);
        }

        [Test]
        public void Frame_That_Unpacks_Over_The_Host_Limit_Ends_The_Session()
        {
            var limits = new NetLimits { maxHostMessageBytes = 100_000 };
            Connect(new ClientSession(_game, this, limits));
            Join();
            var frame = _frames.Encode(NetMessageKind.Lobby, new LobbyMessage { state = new byte[limits.maxHostMessageBytes * 10] });
            Assert.That(frame.Length, Is.LessThan(limits.maxHostMessageBytes));

            _host.Send(frame);
            _session.Update(0f);

            AssertEnded();
        }

        [Test]
        public void Game_That_Throws_On_Update_Received_Ends_The_Session()
        {
            Join();
            _session.UpdateReceived += _ => throw new InvalidOperationException();
            SendUpdate();

            Assert.DoesNotThrow(() => _session.Update(0f));

            AssertEnded();
            Assert.That(_isLost, Is.True);
        }

        [Test]
        public void Game_That_Throws_On_Update_Received_While_Loading_Ends_The_Session()
        {
            SendWelcome();
            SendWorld();
            _session.Update(0f);
            _session.UpdateReceived += _ => throw new InvalidOperationException();
            SendUpdate();

            Assert.That(_session.LoadWorld(), Is.False);

            AssertEnded();
        }

        [Test]
        public void Game_That_Throws_On_Host_Back_Ends_The_Session()
        {
            Join();
            _session.HostBack += () => throw new InvalidOperationException();
            _session.Update(LongSilence);
            Assert.That(_session.IsHostSilent, Is.True);
            SendUpdate();

            Assert.DoesNotThrow(() => _session.Update(0f));

            AssertEnded();
        }

        [Test]
        public void Connecting_Again_Inside_Fingerprint_Leaves_The_New_Link_Its_Own_Hello()
        {
            LoopbackTransport.CreatePair(out var secondHost, out var secondLink);
            var asked = 0;
            var session = SessionWithFingerprint(session =>
            {
                asked++;
                if (asked == 1)
                {
                    session.Connect(secondLink, "Second");
                }
            });
            SendChallenge(_host);

            session.Update(0f);

            Assert.That(secondHost.TryReceive(out _), Is.False, "no challenge came on this link yet");
            Assert.That(session.State, Is.EqualTo(NetClientState.Connecting));

            SendChallenge(secondHost);
            session.Update(0f);

            Assert.That(secondHost.TryReceive(out var frame), Is.True);
            Assert.That(_frames.DecodePlain<HelloMessage>(frame).name, Is.EqualTo("Second"));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public void Leaving_Inside_Fingerprint_Ends_The_Session()
        {
            var session = SessionWithFingerprint(session => session.Disconnect());
            SendChallenge(_host);

            session.Update(0f);

            Assert.That(session.State, Is.EqualTo(NetClientState.Idle));
            Assert.That(_host.TryReceive(out _), Is.False);
            Assert.That(_errors, Is.Empty);
        }

        public void Log(LogLevel level, string message)
        {
            _errors.Add($"{level} {message}");
        }

        private void Connect(ClientSession session)
        {
            LoopbackTransport.CreatePair(out _host, out var link);
            if (_session != session)
            {
                session.Disconnected += (_, _, lost) => _isLost = lost;
            }

            _session = session;
            session.Connect(link, "Client");
            _isLost = false;
        }

        private ClientSession SessionWithFingerprint(Action<ClientSession> asked)
        {
            var game = new FingerprintGame();
            Connect(new ClientSession(game, this));
            game.asked = () => asked(_session);
            return _session;
        }

        private void Join()
        {
            SendWelcome();
            SendWorld();
            _session.Update(0f);
            Assert.That(_session.LoadWorld(), Is.True);
        }

        private void AssertEnded()
        {
            Assert.That(_session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(_host.IsConnected, Is.False);
            Assert.That(_errors.Single(), Does.StartWith("Error"));
        }

        private void SendWelcome(bool inLobby = false)
        {
            Send(NetMessageKind.Welcome, new WelcomeMessage { playerId = 1, inLobby = inLobby });
        }

        private void SendWorld()
        {
            foreach (var part in PartAssembly.Split(BitConverter.GetBytes(3), 2))
            {
                Send(NetMessageKind.SnapshotPart, part);
            }
        }

        private void SendUpdate()
        {
            _host.Send(_frames.Wrap(NetMessageKind.Update, BitConverter.GetBytes(4)));
        }

        private void SendChallenge(ITransport to)
        {
            var gate = new PasswordGate(new NetHostSettings());
            to.Send(_frames.Encode(NetMessageKind.Challenge, new ChallengeMessage { nonce = gate.NewNonce(), salt = gate.Salt }));
        }

        private void Send<T>(NetMessageKind kind, T body)
        {
            _host.Send(_frames.Encode(kind, body));
        }

        private class FingerprintGame : INetClientGame
        {
            public Action asked;

            public byte[] Fingerprint()
            {
                asked();
                return new byte[] { 1 };
            }

            public bool OnSnapshot(byte[] snapshot) => true;

            public bool OnUpdate(byte[] update) => true;
        }
    }
}
