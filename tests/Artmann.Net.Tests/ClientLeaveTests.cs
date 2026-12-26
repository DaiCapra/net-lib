namespace Artmann.Net.Tests
{
    // The game can leave from inside anything the session calls.
    public class ClientLeaveTests : SessionTestBase, ILogger
    {
        private const float LongSilence = 5f;

        private readonly List<string> _calls = new();
        private readonly List<string> _errors = new();
        private CounterGame _clientGame;
        private ClientSession _session;

        // Leaves inside the call of this name, once.
        private string _leaveAt;

        protected override string AdminPassword => "boss";
        protected override INetAdmin Admin => new NoAdmin();

        [SetUp]
        public void Record()
        {
            _calls.Clear();
            _errors.Clear();
            _leaveAt = null;
            _clientGame = new CounterGame { called = Called };
            _session = new ClientSession(_clientGame, this);
            _session.PlayersChanged += () => Called(nameof(_session.PlayersChanged));
            _session.LobbyChanged += () => Called(nameof(_session.LobbyChanged));
            _session.WorldReady += () => Called(nameof(_session.WorldReady));
            _session.HostSilent += () => Called(nameof(_session.HostSilent));
            _session.HostBack += () => Called(nameof(_session.HostBack));
            _session.AdminChanged += _ => Called(nameof(_session.AdminChanged));
            _session.AdminReplied += (_, _) => Called(nameof(_session.AdminReplied));
            _session.UpdateReceived += _ => Called(nameof(_session.UpdateReceived));
            _session.Disconnected += (_, _, _) => Called(nameof(_session.Disconnected));
        }

        [TestCase(nameof(ClientSession.PlayersChanged))]
        [TestCase(nameof(ClientSession.LobbyChanged))]
        [TestCase(nameof(ClientSession.WorldReady))]
        [TestCase(nameof(INetClientGame.OnSnapshot))]
        [TestCase(nameof(ClientSession.UpdateReceived))]
        [TestCase(nameof(INetClientGame.OnUpdate))]
        [TestCase(nameof(INetClientGame.OnReply))]
        [TestCase(nameof(INetClientGame.OnMessage))]
        [TestCase(nameof(ClientSession.AdminChanged))]
        [TestCase(nameof(ClientSession.AdminReplied))]
        [TestCase(nameof(ClientSession.HostSilent))]
        [TestCase(nameof(ClientSession.HostBack))]
        public void Leaving_Inside_A_Callback_Ends_The_Session(string callback)
        {
            LeaveAt(callback);

            PlayThrough();

            AssertLeft();
        }

        [Test]
        public void Leaving_From_A_World_That_Fails_Ends_The_Session()
        {
            _clientGame.failsSnapshots = true;
            LeaveAt(nameof(INetClientGame.OnSnapshot));

            PlayThrough();

            AssertLeft();
        }

        [Test]
        public void Leaving_From_An_Update_That_Fails_Ends_The_Session()
        {
            _clientGame.failsUpdates = true;
            LeaveAt(nameof(INetClientGame.OnUpdate));

            PlayThrough();

            AssertLeft();
        }

        // The frames read while the world loads.
        [Test]
        public void World_Does_Not_Load_After_Leaving()
        {
            ConnectToHost();
            for (var i = 0; i < 10 && _session.State != NetClientState.Ready; i++)
            {
                Frame();
                _session.Update(0f);
            }

            Assert.That(_session.State, Is.EqualTo(NetClientState.Ready));
            game.value++;
            Frame();
            LeaveAt(nameof(ClientSession.UpdateReceived));

            Assert.That(_session.LoadWorld(), Is.False);

            AssertLeft();
        }

        // Frames of the old link must not reach the new session.
        [Test]
        public void Connecting_Again_Inside_A_Callback_Starts_Over()
        {
            ConnectToHost();
            Pump(5);
            Assert.That(_session.State, Is.EqualTo(NetClientState.Joined));
            _clientGame.failsUpdates = true;
            _clientGame.called = callback =>
            {
                if (callback == nameof(INetClientGame.OnUpdate))
                {
                    _clientGame.called = _ => { };
                    _clientGame.failsUpdates = false;
                    ConnectToHost();
                }
            };

            game.value++;
            Pump(1);
            Assert.That(_session.State, Is.EqualTo(NetClientState.Connecting));
            Pump(5);

            Assert.That(_session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(_session.PlayerId, Is.EqualTo(2));
            Assert.That(_errors, Is.Empty);
        }

        // The later link wins: the one opened inside is closed, not lost.
        [Test]
        public void Connecting_Inside_The_Leave_Of_A_Connect_Closes_That_Link()
        {
            ConnectToHost();
            Pump(5);
            var inner = OpenLink();
            var isInner = false;
            _session.Disconnected += (_, _, _) =>
            {
                Assert.That(isInner, Is.False, "told of once");
                isInner = true;
                _session.Connect(inner, new HelloMessage { protocol = NetProtocol.Version, name = "Inner" }, "");
            };

            ConnectToHost();
            Pump(5);

            Assert.That(isInner, Is.True);
            Assert.That(inner.IsConnected, Is.False);
            Assert.That(_session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(host.Players.Last().name, Is.EqualTo("Client"));
        }

        public void Log(LogLevel level, string message)
        {
            _errors.Add(message);
        }

        // A session in which every callback comes: the lobby, the world, play, a silent host and one that is back.
        private void PlayThrough()
        {
            host.OpenLobby();
            ConnectToHost();
            Pump(3);
            host.StartGame();
            Pump(3);

            game.value++;
            host.SendAll(new byte[] { 1 });
            _session.Send(1, new byte[] { 5 });
            _session.LoginAdmin(AdminPassword);
            _session.SendAdminCommand("save");
            Pump(3);

            _session.Update(LongSilence);
            Pump(1);
        }

        private void Pump(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Frame();
                _session.Update(0f);
                if (_session.State == NetClientState.Ready)
                {
                    _session.LoadWorld();
                }
            }
        }

        private void ConnectToHost()
        {
            _session.Connect(OpenLink(), new HelloMessage { protocol = NetProtocol.Version, name = "Client" }, "");
        }

        private void LeaveAt(string callback)
        {
            _leaveAt = callback;
        }

        private void Called(string callback)
        {
            if (callback != _leaveAt)
            {
                _calls.Add(callback);
                return;
            }

            _leaveAt = null;
            _calls.Clear();
            _session.Disconnect();
        }

        private void AssertLeft()
        {
            Assert.That(_leaveAt, Is.Null, "the callback never came");
            Assert.That(_session.State, Is.EqualTo(NetClientState.Idle));
            Assert.That(_calls, Is.EqualTo(new[] { nameof(_session.Disconnected) }));
            Assert.That(_errors, Is.Empty);
        }

        private class NoAdmin : INetAdmin
        {
            public IReadOnlyList<byte[]> Keys => Array.Empty<byte[]>();

            public NetAdminReply Run(int playerId, string command, string argument)
            {
                return default;
            }
        }
    }
}
