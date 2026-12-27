namespace Artmann.Net.Tests
{
    // A client asks for a challenge, then answers it with a typed password or a key it kept. The latest
    // login asked for is the one that is answered.
    public class AdminLoginTests : SessionTestBase, ILogger
    {
        private static readonly (byte[] privateKey, byte[] publicKey) Known = new PasswordProof().NewAdminKeys();
        private static readonly byte[] KnownKey = Known.privateKey;
        private static readonly byte[] UnknownKey = new PasswordProof().NewAdminKeys().privateKey;

        private readonly KeyAdmin _admin = new();
        private readonly List<string> _lines = new();

        protected override ILogger Logger => this;
        protected override string AdminPassword => "boss";
        protected override INetAdmin Admin => _admin;

        [SetUp]
        public void KnowTheKey()
        {
            _admin.keys.Clear();
            _admin.keys.Add(Known.publicKey);
        }

        [Test]
        public void Password_Replaces_A_Key_Still_Waiting_For_The_Challenge()
        {
            var client = Join();
            var answers = Answers(client);

            client.session.LoginAdminKey(UnknownKey);
            client.session.LoginAdmin(AdminPassword);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "password True" }));
        }

        [Test]
        public void Key_Replaces_A_Password_Still_Waiting_For_The_Challenge()
        {
            var client = Join();
            var answers = Answers(client);

            client.session.LoginAdmin("nope");
            client.session.LoginAdminKey(KnownKey);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "key True" }));
        }

        // The wrong one never goes out, so it starts no cooldown.
        [Test]
        public void Password_Typed_Again_Replaces_The_First()
        {
            var client = Join();
            var answers = Answers(client);

            client.session.LoginAdmin("nope");
            client.session.LoginAdmin(AdminPassword);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "password True" }));
        }

        // The key's proof is on its way: the password asks for a challenge of its own.
        [Test]
        public void Password_After_The_Key_Was_Sent_Is_Answered_Too()
        {
            var client = Join();
            var answers = Answers(client);

            client.session.LoginAdminKey(KnownKey);
            Frame();
            Assert.That(answers, Is.Empty);
            client.session.LoginAdmin(AdminPassword);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "key True", "password True" }));
        }

        // The host reads nothing but a hello until it has one.
        [Test]
        public void Login_Before_The_Hello_Waits_For_It()
        {
            var client = Connect();
            var answers = Answers(client);

            client.session.LoginAdminKey(UnknownKey);
            client.session.LoginAdmin(AdminPassword);
            FramesUntil(() => client.session.State == NetClientState.Ready);
            Assert.That(client.session.LoadWorld(), Is.True);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "password True" }));
        }

        // A kept key the host no longer takes is no guess at the password.
        [Test]
        public void Password_After_A_Refused_Key_Is_Accepted()
        {
            var client = Join();
            var answers = Answers(client);

            client.session.LoginAdminKey(UnknownKey);
            Frames(5);
            client.session.LoginAdmin(AdminPassword);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "key False", "password True" }));
        }

        [Test]
        public void Right_Password_After_A_Wrong_One_Waits_For_The_Cooldown()
        {
            var client = Join();
            var answers = Answers(client);

            client.session.LoginAdmin("nope");
            Frames(5);
            client.session.LoginAdmin(AdminPassword);
            Frames(5);

            Assert.That(answers, Is.EqualTo(new[] { "password False", "password False" }));
        }

        // The host's own message comes first, and is not the login's answer. Nor is the promotion's key, which comes last.
        [TestCase(true, "none True", "password True", "stored True")]
        [TestCase(false, "none False", "password True")]
        public void Promotion_Or_Demotion_During_A_Login_Leaves_The_Login_Its_Answer(bool promotes, params string[] expected)
        {
            var client = Join();
            var answers = Answers(client);
            client.session.LoginAdmin(AdminPassword);
            Frame();

            if (promotes)
            {
                host.GrantAdmin(client.session.PlayerId);
            }
            else
            {
                host.RevokeAdmin(client.session.PlayerId);
            }

            Frames(5);

            Assert.That(answers, Is.EqualTo(expected));
        }

        [Test]
        public void Key_Of_An_Admin_Is_The_One_They_Logged_In_With()
        {
            var client = Join();
            var playerId = client.session.PlayerId;
            Assert.That(host.AdminKeyOf(playerId), Is.Null);

            client.session.LoginAdminKey(UnknownKey);
            Frames(5);
            Assert.That(host.AdminKeyOf(playerId), Is.Null);

            client.session.LoginAdminKey(KnownKey);
            Frames(5);
            Assert.That(host.AdminKeyOf(playerId), Is.EqualTo(Known.publicKey));

            client.session.Disconnect();
            Frames(2);
            Assert.That(host.AdminKeyOf(playerId), Is.Null);
        }

        [Test]
        public void Key_Of_An_Admin_Is_The_One_They_Gave_Until_Revoked()
        {
            var playerId = Join().session.PlayerId;

            host.GrantAdmin(playerId);
            Assert.That(host.AdminKeyOf(playerId), Is.Null);
            Frames(2);
            Assert.That(host.AdminKeyOf(playerId), Is.Not.Null.And.EqualTo(_admin.keys.Last()));

            host.RevokeAdmin(playerId);
            Assert.That(host.AdminKeyOf(playerId), Is.Null);
        }

        [Test]
        public void Admin_By_The_Password_Has_No_Key()
        {
            var client = Join();

            client.session.LoginAdmin(AdminPassword);
            Frames(5);

            Assert.That(client.session.IsAdmin, Is.True);
            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.Null);
        }

        // The host has no join password, so no one from that address can get it wrong.
        [Test]
        public void Wrong_Admin_Password_Keeps_Nobody_From_Joining()
        {
            var client = Join();
            client.session.LoginAdmin("nope");
            Frames(5);

            Join();

            Assert.That(host.Players.Count, Is.EqualTo(3));
        }

        [Test]
        public void Admin_Command_Is_Logged_On_One_Line_And_Cut()
        {
            var client = Join();
            host.GrantAdmin(client.session.PlayerId);
            _lines.Clear();

            client.session.SendAdminCommand("say", "a\nb" + new string('c', 1000));
            Frame();

            Assert.That(_lines.Single(), Does.StartWith("Admin Client: say abc"));
            Assert.That(_lines.Single().Length, Is.LessThan(300));
        }

        public void Log(LogLevel level, string message)
        {
            _lines.Add(message);
        }

        // Else every guess at the password could be called a key, and never wait.
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void Password_Proof_Counts_Only_As_A_Password(bool isSentAsKey, bool isAdmin)
        {
            var proof = new PasswordProof();
            var link = OpenLink();
            Frame();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Guesser")));
            Frames(2);
            link.Send(frames.EncodePlain(NetMessageKind.AdminChallengeRequest, 0));
            Frames(2);
            var challenge = frames.Decode<ChallengeMessage>(Received(link, NetMessageKind.AdminChallenge).Single());

            var key = proof.AdminKeyOf(AdminPassword, challenge.salt);
            var login = new AdminLoginMessage
            {
                proof = proof.AdminProofOf(key, challenge.nonce, null), isKey = isSentAsKey, publicKey = Known.publicKey,
            };
            link.Send(frames.EncodePlain(NetMessageKind.AdminLogin, login));
            Frames(2);

            var answer = frames.Decode<AdminStateMessage>(Received(link, NetMessageKind.AdminState).Single());
            Assert.That(answer.isAdmin, Is.EqualTo(isAdmin));
            Assert.That(answer.isLoginAnswer, Is.True);
        }

        private static List<string> Answers(Client client)
        {
            var answers = new List<string>();
            client.session.AdminChanged += state =>
            {
                var login = state.isKeyLogin ? "key" : state.isPasswordLogin ? "password" : state.key != null ? "stored" : "none";
                answers.Add($"{login} {state.isAdmin}");
            };
            return answers;
        }
    }
}
