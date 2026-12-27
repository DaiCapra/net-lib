namespace Artmann.Net.Tests
{
    // The players list: who is in it, and when it goes out.
    public class HostPlayersTests : SessionTestBase, ILogger
    {
        private readonly KeyAdmin _admin = new();
        private readonly List<string> _lines = new();
        private string _adminPassword = "";

        protected override INetAdmin Admin => _admin;
        protected override string AdminPassword => _adminPassword;
        protected override ILogger Logger => this;

        [SetUp]
        public void Reset()
        {
            _admin.keys.Clear();
            _lines.Clear();
            _adminPassword = "";
        }

        [Test]
        public void Login_That_Changes_Nothing_Is_Answered_But_Not_Broadcast()
        {
            var link = JoinByHand();
            Frames(2);
            Received(link, NetMessageKind.Players);
            var changes = 0;
            host.PlayersChanged += () => changes++;

            link.Send(frames.EncodePlain(NetMessageKind.AdminLogin, new AdminLoginMessage()));
            Frame();

            var kinds = new List<NetMessageKind>();
            while (link.TryReceive(out var frame))
            {
                kinds.Add(frames.KindOf(frame));
            }

            Assert.That(kinds, Has.Member(NetMessageKind.AdminState).And.No.Member(NetMessageKind.Players));
            Assert.That(changes, Is.Zero);
        }

        [Test]
        public void Promotion_And_Demotion_Are_Broadcast_Once_Each()
        {
            var client = Join();
            Frames(2);
            var changes = 0;
            host.PlayersChanged += () => changes++;

            host.GrantAdmin(client.session.PlayerId);
            Frames(3);
            Assert.That(changes, Is.EqualTo(1));

            host.RevokeAdmin(client.session.PlayerId);
            host.RevokeAdmin(client.session.PlayerId);
            Frames(3);
            Assert.That(changes, Is.EqualTo(2));
        }

        [Test]
        public void Player_Who_Left_As_Another_Joined_Can_Still_Be_Looked_Up()
        {
            var leaver = Join();
            var joiner = OpenLink();
            Frame();
            string name = null;
            host.PlayerLeft += (playerId, _) => name = host.FindPlayer(playerId)?.name;

            leaver.session.Disconnect();
            joiner.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Joiner")));
            Frame();

            Assert.That(name, Is.EqualTo("Client"));
            Assert.That(host.Players.Select(player => player.name), Is.EqualTo(new[] { "Host", "Joiner" }));
        }

        [TestCase("", false, false)]
        [TestCase("", true, true)]
        [TestCase("boss", false, true)]
        public void Welcome_Says_Whether_An_Admin_Login_Can_Succeed(string adminPassword, bool hasKey, bool hasAdmin)
        {
            _adminPassword = adminPassword;
            if (hasKey)
            {
                _admin.keys.Add(new PasswordProof().NewAdminKeys().publicKey);
            }

            Listen(new NetLimits());

            Assert.That(Join().session.HostHasAdmin, Is.EqualTo(hasAdmin));
        }

        // A handler's exception can repeat what the client sent.
        [Test]
        public void Exception_Of_A_Handler_Is_Logged_On_One_Line_And_Cut()
        {
            host.OnMessage<string>((_, text) => throw new FormatException(text));
            var client = Join();
            _lines.Clear();

            client.session.SendMessage("a\nb" + new string('c', 1000));
            Frame();

            Assert.That(_lines.Single(), Does.Contain(": abc"));
            Assert.That(_lines.Single().Length, Is.LessThan(300));
        }

        public void Log(LogLevel level, string message)
        {
            _lines.Add(message);
        }

        private ITransport JoinByHand()
        {
            var link = OpenLink();
            Frame();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("By hand")));
            Frame();
            return link;
        }
    }
}
