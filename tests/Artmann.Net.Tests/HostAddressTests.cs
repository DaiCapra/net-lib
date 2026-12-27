namespace Artmann.Net.Tests
{
    // What the host counts by address: waiting links, wrong passwords, bans and worlds.
    public class HostAddressTests : SessionTestBase, INetBans, ILogger
    {
        private const string First = "2001:db8:1:2::1";
        private const string SameNetwork = "2001:db8:1:2:aaaa::9";
        private const string OtherNetwork = "2001:db8:1:3::1";
        private const string Key = "2001:db8:1:2::/64";
        private const float Interval = 2f;

        private readonly List<string> _banned = new();
        private readonly List<string> _lines = new();
        private readonly KeyAdmin _admin = new();
        private AddressListener _listener;
        private bool _failsBans;
        private string _password;

        protected override string Password => _password;
        protected override string AdminPassword => "boss";
        protected override INetAdmin Admin => _admin;
        protected override ILogger Logger => this;

        [SetUp]
        public void Reset()
        {
            _banned.Clear();
            _lines.Clear();
            _failsBans = false;
            Start(null);
        }

        protected override INetListener StartListener()
        {
            return _listener = new AddressListener();
        }

        protected override ITransport OpenLink()
        {
            return _listener.Connect();
        }

        [Test]
        public void Addresses_Of_One_Network_Share_The_Waiting_Slots()
        {
            var links = Enumerable.Range(1, new NetLimits().maxPendingPerAddress + 1).Select(i => OpenLink($"2001:db8:1:2::{i}")).ToList();
            var other = OpenLink(OtherNetwork);

            Frame();

            Assert.That(links.Last().IsConnected, Is.False);
            Assert.That(links.Count(link => link.IsConnected), Is.EqualTo(links.Count - 1));
            Assert.That(other.IsConnected, Is.True);
        }

        [Test]
        public void Wrong_Password_Cools_Down_The_Whole_Network()
        {
            Start("secret");
            Settle(ConnectFrom(First, "nope"));

            var same = ConnectFrom(SameNetwork);
            var other = ConnectFrom(OtherNetwork);
            Settle(same);
            Settle(other);

            Assert.That(same.session.Refusal, Is.EqualTo(NetRefusal.WrongPassword));
            Assert.That(other.session.State, Is.EqualTo(NetClientState.Ready));
        }

        [Test]
        public void Wrong_Admin_Password_Cools_Down_The_Whole_Network_And_Logs_The_Full_Address()
        {
            var first = ConnectFrom(First);
            Settle(first);
            first.session.LoadWorld();
            first.session.LoginAdmin("nope");
            Frames(4);
            Frame(Interval);

            var second = ConnectFrom(SameNetwork);
            Settle(second);
            second.session.LoadWorld();
            second.session.LoginAdmin(AdminPassword);
            Frames(4);

            Assert.That(second.session.IsAdmin, Is.False);
            Assert.That(_lines, Has.One.EqualTo($"Wrong admin password from {First}"));
        }

        [Test]
        public void Ban_Closes_Every_Link_Of_The_Network_And_Keeps_It_Out()
        {
            var first = ConnectFrom(First);
            Settle(first);
            Frame(Interval);
            var second = ConnectFrom(SameNetwork);
            var other = ConnectFrom(OtherNetwork);
            Settle(second);
            Settle(other);
            var waiting = OpenLink(SameNetwork);
            Frame();

            host.Ban(first.session.PlayerId);
            Frames(2);

            Assert.That(_banned, Is.EqualTo(new[] { Key }));
            Assert.That(first.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(second.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(waiting.IsConnected, Is.False);
            Assert.That(other.session.State, Is.EqualTo(NetClientState.Ready));

            var again = ConnectFrom(SameNetwork);
            Settle(again);
            Assert.That(again.session.Refusal, Is.EqualTo(NetRefusal.Banned));
        }

        [Test]
        public void Ban_That_Can_Not_Be_Kept_Still_Closes_The_Link()
        {
            var client = ConnectFrom(First);
            Settle(client);
            _failsBans = true;

            Assert.That(() => host.Ban(client.session.PlayerId), Throws.InstanceOf<IOException>());
            Frames(2);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(host.ClientCount, Is.Zero);
        }

        [Test]
        public void Address_Of_A_Player_Is_The_Full_One()
        {
            var client = ConnectFrom(First);
            Settle(client);

            Assert.That(host.AddressOf(client.session.PlayerId), Is.EqualTo(First));
        }

        // The one before left right away, so the upload slot is free.
        [Test]
        public void Next_World_For_One_Network_Waits()
        {
            var first = ConnectFrom(First);
            Settle(first);
            first.session.Disconnect();
            var second = ConnectFrom(SameNetwork);
            var other = ConnectFrom(OtherNetwork);
            Settle(other);

            Frame(Interval - 0.5f);
            Frames(3);
            Assert.That(other.session.State, Is.EqualTo(NetClientState.Ready));
            Assert.That(second.session.State, Is.EqualTo(NetClientState.Downloading));
            Assert.That(second.session.IsSnapshotQueued, Is.True);

            Frame(0.5f);
            Frames(3);
            Assert.That(second.session.State, Is.EqualTo(NetClientState.Ready));
        }

        [TestCase("")]
        [TestCase(null)]
        [TestCase("127.0.0.1")]
        [TestCase("::1")]
        [TestCase("::ffff:127.0.0.1")]
        [TestCase(LoopbackTransport.DefaultAddress)]
        public void World_For_This_Machine_Or_No_Address_Does_Not_Wait(string? address)
        {
            Settle(ConnectFrom(address));
            var second = ConnectFrom(address);
            Settle(second);

            Assert.That(second.session.State, Is.EqualTo(NetClientState.Ready));
        }

        [Test]
        public void World_Interval_Of_Zero_Is_Off()
        {
            Listen(new NetLimits { snapshotAddressIntervalSeconds = 0f });
            Settle(ConnectFrom(First));
            var second = ConnectFrom(First);
            Settle(second);

            Assert.That(second.session.State, Is.EqualTo(NetClientState.Ready));
        }

        public bool IsBanned(string address)
        {
            return _banned.Contains(address);
        }

        public void Ban(string address)
        {
            if (_failsBans)
            {
                throw new IOException("The disk is full.");
            }

            _banned.Add(address);
        }

        public void Log(LogLevel level, string message)
        {
            _lines.Add(message);
        }

        private void Start(string password)
        {
            _password = password;
            listener = StartListener();
            host.Listen(listener, new NetHostSettings
            {
                maxPlayers = 8, password = password, admin = _admin, adminPassword = AdminPassword, bans = this,
            });
        }

        private ITransport OpenLink(string address)
        {
            _listener.address = address;
            return OpenLink();
        }

        private Client ConnectFrom(string address, string password = null)
        {
            _listener.address = address;
            return Connect(password: password);
        }

        private void Settle(Client client)
        {
            FramesUntil(() => client.session.State is NetClientState.Ready or NetClientState.Refused, 10);
        }
    }
}
