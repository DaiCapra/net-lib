namespace Artmann.Net.Tests
{
    // The game can stop its session, or start another, from inside anything the session calls.
    public class HostStopTests : SessionTestBase, INetAdmin
    {
        private readonly List<string> _calls = new();
        private readonly List<int> _left = new();

        // Runs inside the call of this name, once.
        private string _at;
        private Action _action;

        protected override INetAdmin Admin => this;

        public IReadOnlyList<byte[]> Keys => Array.Empty<byte[]>();

        [SetUp]
        public void Record()
        {
            _calls.Clear();
            _left.Clear();
            _at = null;
            game.called = Called;
            host.PlayerJoined += _ => Called(nameof(host.PlayerJoined));
            host.PlayerLeft += (playerId, _) =>
            {
                _left.Add(playerId);
                Called(nameof(host.PlayerLeft));
            };
            host.PlayersChanged += () => Called(nameof(host.PlayersChanged));
            host.WorldSent += _ => Called(nameof(host.WorldSent));
            host.ReplySent += (_, _) => Called(nameof(host.ReplySent));
        }

        [TestCase(nameof(INetHostGame.OnCommand))]
        [TestCase(nameof(INetHostGame.OnMessage))]
        [TestCase(nameof(INetHostGame.WriteSnapshot))]
        [TestCase(nameof(INetHostGame.WriteUpdate))]
        [TestCase(nameof(INetAdmin.Run))]
        [TestCase(nameof(INetAdmin.KeyGiven))]
        [TestCase(nameof(HostSession.PlayerJoined))]
        [TestCase(nameof(HostSession.PlayerLeft))]
        [TestCase(nameof(HostSession.PlayersChanged))]
        [TestCase(nameof(HostSession.WorldSent))]
        [TestCase(nameof(HostSession.ReplySent))]
        public void Stop_Inside_A_Callback_Ends_The_Session(string callback)
        {
            var clients = BusyFrame(callback, () => host.Stop());

            Assert.That(host.IsListening, Is.False);
            Assert.That(host.Players, Is.Empty);
            Assert.That(clients.Select(client => client.session.State), Is.All.EqualTo(NetClientState.Disconnected));

            // Every player is told of once, and nothing else is.
            Assert.That(_calls, Is.All.EqualTo(nameof(host.PlayerLeft)));
            Assert.That(_left, Is.Unique);
        }

        [TestCase(nameof(INetHostGame.OnCommand))]
        [TestCase(nameof(INetHostGame.WriteSnapshot))]
        [TestCase(nameof(INetHostGame.WriteUpdate))]
        [TestCase(nameof(HostSession.PlayerJoined))]
        [TestCase(nameof(HostSession.PlayerLeft))]
        [TestCase(nameof(HostSession.PlayersChanged))]
        public void Listen_Inside_A_Callback_Starts_A_New_Session(string callback)
        {
            BusyFrame(callback, () => Listen(new NetLimits()));

            Assert.That(host.IsListening, Is.True);
            Assert.That(host.Players.Count, Is.EqualTo(1));
            var client = Join();
            Assert.That(client.session.PlayerId, Is.EqualTo(1));
            Assert.That(host.Players.Count, Is.EqualTo(2));
        }

        [Test]
        public void Stop_While_Stopping_Tells_Of_Each_Player_Once()
        {
            Join();
            Join();
            Join();
            var left = new List<string>();
            host.PlayerLeft += (playerId, remaining) =>
            {
                left.Add($"{playerId}, {remaining} remain");

                // Limited, so a session that calls back for ever fails instead of overflowing the stack.
                if (left.Count < 10)
                {
                    host.Stop();
                }
            };

            host.Stop();

            Assert.That(left, Is.EqualTo(new[] { "1, 3 remain", "2, 2 remain", "3, 1 remain" }));
            Assert.That(host.IsListening, Is.False);
        }

        [Test]
        public void Listen_While_Stopping_Keeps_The_New_Session()
        {
            Join();
            Join();
            At(nameof(host.PlayerLeft), () => Listen(new NetLimits()));

            host.Stop();

            Assert.That(host.IsListening, Is.True);
            Assert.That(Join().session.PlayerId, Is.EqualTo(1));
        }

        [Test]
        public void Stop_While_Writing_The_Lobby_Ends_The_Session()
        {
            host.OpenLobby();
            var first = Connect();
            var second = Connect();
            FramesUntil(() => second.session.State == NetClientState.Lobby);

            host.SetLobbyState(() =>
            {
                host.Stop();
                return new byte[] { 1 };
            });
            Frame();

            Assert.That(host.IsListening, Is.False);
            Assert.That(first.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(second.session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        // The lobby is written for the player who joins, before the game hears of them.
        [Test]
        public void Stop_While_Greeting_A_Player_Ends_The_Session()
        {
            host.OpenLobby();
            host.SetLobbyState(() =>
            {
                host.Stop();
                return new byte[] { 1 };
            });
            Connect();

            Frames(3);

            Assert.That(host.IsListening, Is.False);
            Assert.That(host.Players, Is.Empty);
            Assert.That(_calls, Is.EqualTo(new[] { nameof(host.PlayerLeft) }));
        }

        // The later listener wins: the one opened inside is stopped, not lost.
        [Test]
        public void Listen_Inside_The_Stop_Of_A_Listen_Stops_That_Listener()
        {
            Join();
            var inner = new LoopbackListener();
            var link = inner.Connect();
            At(nameof(host.PlayerLeft), () => host.Listen(inner, new NetHostSettings()));
            var outer = new LoopbackListener();

            host.Listen(outer, new NetHostSettings());
            listener = outer;

            Assert.That(link.IsConnected, Is.False);
            Assert.That(Join().session.PlayerId, Is.EqualTo(1));
        }

        [Test]
        public void Stop_While_Stopping_Keeps_The_First_Reason()
        {
            var reasons = new List<NetDisconnectReason>();
            for (var i = 0; i < 2; i++)
            {
                Join().session.Disconnected += (_, reason, _) => reasons.Add(reason);
            }

            At(nameof(host.PlayerLeft), () => host.Stop());
            host.Stop(NetDisconnectReason.StartFailed);
            Frame();
            Assert.That(reasons, Is.EqualTo(new[] { NetDisconnectReason.StartFailed, NetDisconnectReason.StartFailed }));

            // The next session's stop has a reason of its own.
            Listen(new NetLimits());
            Join().session.Disconnected += (_, reason, _) => reasons.Add(reason);
            host.Stop();
            Frame();
            Assert.That(reasons.Last(), Is.EqualTo(NetDisconnectReason.HostClosed));
        }

        [Test]
        public void Lobby_Written_While_Stopping_Is_Not_The_Next_Sessions()
        {
            host.OpenLobby();
            host.SetLobbyState(() =>
            {
                host.Stop();
                return new byte[] { 1 };
            });
            Connect();
            Frames(3);

            Listen(new NetLimits());
            host.OpenLobby();
            var client = Connect();
            FramesUntil(() => client.session.State == NetClientState.Lobby, 5);

            Assert.That(client.session.Lobby, Is.Empty);
        }

        [Test]
        public void Stop_Closes_A_Link_Not_Accepted_Yet()
        {
            var link = OpenLink();

            host.Stop();

            Assert.That(link.IsConnected, Is.False);
        }

        public NetAdminReply Run(int playerId, string command, string argument)
        {
            Called(nameof(Run));
            return new NetAdminReply { ok = true };
        }

        public bool KeyGiven(int playerId, byte[] publicKey)
        {
            Called(nameof(KeyGiven));
            return true;
        }

        // One frame in which every callback comes: commands and messages, a player joining and one leaving.
        private List<Client> BusyFrame(string callback, Action action)
        {
            var first = Join();
            var leaver = Join();
            var last = Join();
            var joiner = Connect();
            Assert.That(joiner.session.State, Is.EqualTo(NetClientState.Connecting));
            host.Receive(0f);
            joiner.session.Update(0f);
            host.GrantAdmin(first.session.PlayerId);

            first.session.Send(1, new byte[] { 5 });
            first.session.SendMessage(new byte[] { 1 });
            first.session.SendAdminCommand("save");
            leaver.session.Disconnect();

            _calls.Clear();
            At(callback, action);
            Frames(2);

            Assert.That(_at, Is.Null, $"{callback} was never called");
            return new List<Client> { first, last, joiner };
        }

        private void At(string callback, Action action)
        {
            _at = callback;
            _action = action;
        }

        private void Called(string callback)
        {
            if (callback != _at)
            {
                _calls.Add(callback);
                return;
            }

            _at = null;
            _calls.Clear();
            _action();
        }
    }
}
