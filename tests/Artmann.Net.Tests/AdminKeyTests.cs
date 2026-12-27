using System.Security.Cryptography;

namespace Artmann.Net.Tests
{
    // A promoted player's game makes a key pair, and only the public key leaves it.
    public class AdminKeyTests : SessionTestBase
    {
        private readonly PasswordProof _proof = new();
        private KeyAdmin _admin;
        private WireLink _link;

        protected override INetAdmin Admin => _admin = new KeyAdmin();

        protected override ITransport OpenLink()
        {
            return _link = new WireLink(base.OpenLink());
        }

        [Test]
        public void Promoted_Player_Logs_In_With_The_Key_On_The_Next_Join()
        {
            var client = Join();
            var key = Promote(client);
            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.EqualTo(_admin.keys.Single()));
            Assert.That(_proof.IsPublicKey(_admin.keys.Single()), Is.True);
            client.session.Disconnect();

            var again = Join();
            Assert.That(KeyLogin(again, key), Is.True);
            Assert.That(host.AdminKeyOf(again.session.PlayerId), Is.EqualTo(_admin.keys.Single()));
        }

        [Test]
        public void No_Frame_Holds_The_Private_Key()
        {
            var client = Join();
            var key = Promote(client);
            KeyLogin(client, key);
            using var pair = ECDsa.Create();
            pair.ImportPkcs8PrivateKey(key, out _);
            var secret = pair.ExportParameters(true).D;

            var frameList = _link.sent.Concat(_link.received).ToList();
            Assert.That(frameList.Where(frame => Holds(frame, secret) || Holds(frame, key)), Is.Empty);
            Assert.That(_link.sent.Count(frame => Holds(frame, _admin.keys.Single())), Is.EqualTo(2));

            // The host's word is only that the player is admin, and that it asks for a key.
            var promotion = _link.received.First(frame => frames.KindOf(frame) == NetMessageKind.AdminState);
            Assert.That(promotion, Is.EqualTo(frames.Encode(NetMessageKind.AdminState, new AdminStateMessage { isAdmin = true, keyAsk = 1 })));
        }

        [Test]
        public void Key_That_Nobody_Asked_For_Is_Ignored()
        {
            var client = Join();

            SendKey(0);
            SendKey(1);
            Frames(2);

            Assert.That(_admin.givers, Is.Empty);
            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.Null);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        [Test]
        public void Second_Key_For_One_Promotion_Is_Ignored()
        {
            var client = Join();
            Promote(client);
            var first = _admin.keys.Single();

            SendKey(1);
            Frames(2);

            Assert.That(_admin.keys, Is.EqualTo(new[] { first }));
            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.EqualTo(first));
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        // The game keeps the key of the last promotion, so the host must too.
        [TestCase(false)]
        [TestCase(true)]
        public void Two_Promotions_At_Once_Leave_The_Key_The_Game_Kept(bool isRevokedBetween)
        {
            var client = Join();
            byte[] key = null;
            client.session.AdminChanged += state => key = state.key ?? key;

            host.GrantAdmin(client.session.PlayerId);
            if (isRevokedBetween)
            {
                host.RevokeAdmin(client.session.PlayerId);
            }

            host.GrantAdmin(client.session.PlayerId);
            Frames(3);

            Assert.That(_admin.keys, Has.Count.EqualTo(1));
            Assert.That(KeyLogin(client, key), Is.True);
        }

        [Test]
        public void Demotion_Before_The_Key_Arrives_Cancels_It()
        {
            var client = Join();
            host.GrantAdmin(client.session.PlayerId);
            host.RevokeAdmin(client.session.PlayerId);

            Frames(3);

            Assert.That(_link.sent.Count(frame => frames.KindOf(frame) == NetMessageKind.AdminKey), Is.EqualTo(1));
            Assert.That(_admin.givers, Is.Empty);
            Assert.That(client.session.IsAdmin, Is.False);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        [Test]
        public void Old_Key_Stands_While_The_New_One_Is_Handed_Over()
        {
            var client = Join();
            Promote(client);
            var old = _admin.keys.Single();
            byte[] during = null;
            _admin.onKeyGiven = playerId => during = host.AdminKeyOf(playerId);

            Promote(client);

            Assert.That(during, Is.EqualTo(old));
            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.EqualTo(_admin.keys.Last()).And.Not.EqualTo(old));
        }

        [Test]
        public void Key_That_Was_Not_Kept_Leaves_The_Old_One()
        {
            var client = Join();
            Promote(client);
            _admin.keepsKeys = false;

            TryPromote(client);

            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.EqualTo(_admin.keys.Single()));
            Assert.That(client.session.IsAdmin, Is.True);
        }

        // The admin could not write it, or the session didn't take it.
        [TestCase(true)]
        [TestCase(false)]
        public void Key_That_Was_Not_Stored_Does_Not_Reach_The_Game(bool isRefusedByAdmin)
        {
            var client = Join();
            var old = Promote(client);
            _admin.keepsKeys = !isRefusedByAdmin;
            if (!isRefusedByAdmin)
            {
                // Read before the client's own.
                SendKey(2, new byte[32]);
            }

            Assert.That(TryPromote(client), Is.Null);
            Assert.That(client.session.IsAdmin, Is.True);
            client.session.Disconnect();

            Assert.That(KeyLogin(Join(), old), Is.True);
        }

        [Test]
        public void Promoting_Again_Replaces_The_Key_Once_Stored()
        {
            var client = Join();
            var old = Promote(client);
            var changes = new List<NetAdminState>();
            var answers = new List<int>();
            client.session.AdminChanged += state =>
            {
                changes.Add(state);
                answers.Add(_link.received.Count(IsKeyAnswer));
            };

            host.GrantAdmin(client.session.PlayerId);
            Frames(3);

            // Admin first, and the key with the answer: the second one on this link.
            Assert.That(changes.Select(state => state.isAdmin), Is.EqualTo(new[] { true, true }));
            Assert.That(changes[0].key, Is.Null);
            Assert.That(changes[1].key, Is.Not.Null.And.Not.EqualTo(old));
            Assert.That(answers, Is.EqualTo(new[] { 1, 2 }));

            _admin.keys.RemoveAt(0);
            host.RevokeAdmin(client.session.PlayerId);
            Assert.That(KeyLogin(client, changes[1].key), Is.True);
        }

        // Of an earlier promotion, of one that never was, and the number of a session without one.
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(3)]
        public void Answer_To_Another_Ask_Is_Ignored(int ask)
        {
            var client = Join();
            Promote(client);
            _link.change = frame => IsKeyAnswer(frame) ? KeyAnswer(ask) : frame;

            Assert.That(TryPromote(client), Is.Null);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));

            // The right one still counts.
            byte[] key = null;
            client.session.AdminChanged += state => key = state.key;
            _link.change = frame => frames.KindOf(frame) == NetMessageKind.AdminState ? KeyAnswer(2) : frame;
            host.RevokeAdmin(client.session.PlayerId);
            Frames(1);
            Assert.That(key, Is.Not.Null);
        }

        [Test]
        public void Answer_That_Nobody_Waits_For_Is_Ignored()
        {
            var client = Join();
            var changes = 0;
            client.session.AdminChanged += _ => changes++;
            _link.change = frame => frames.KindOf(frame) == NetMessageKind.AdminState ? KeyAnswer(0) : frame;

            host.RevokeAdmin(client.session.PlayerId);
            Frames(2);

            Assert.That(_link.received.Count(IsKeyAnswer), Is.EqualTo(1));
            Assert.That(changes, Is.Zero);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        [Test]
        public void Key_Of_An_Earlier_Link_Is_Forgotten()
        {
            var client = Join();
            byte[] key = null;
            client.session.AdminChanged += state => key = state.key ?? key;
            host.GrantAdmin(client.session.PlayerId);
            client.session.Update(0f);
            Assert.That(client.session.IsAdmin, Is.True);

            client.session.Connect(OpenLink(), "Client");
            FramesUntil(() => client.session.State == NetClientState.Ready);
            client.session.LoadWorld();
            _link.change = frame => frames.KindOf(frame) == NetMessageKind.AdminState ? KeyAnswer(1) : frame;
            host.RevokeAdmin(client.session.PlayerId);
            Frames(2);

            Assert.That(_link.received.Count(IsKeyAnswer), Is.EqualTo(1));
            Assert.That(key, Is.Null);
        }

        // Nothing where the message should be.
        [Test]
        public void Answer_That_Can_Not_Be_Read_Ends_The_Session()
        {
            var client = Join();
            _link.change = frame => IsKeyAnswer(frame) ? frames.Encode<AdminKeyAnswerMessage>(NetMessageKind.AdminKeyAnswer, null) : frame;

            Assert.That(TryPromote(client), Is.Null);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        [Test]
        public void Demotion_While_The_Key_Is_Handed_Over_Leaves_No_Key()
        {
            var client = Join();
            _admin.onKeyGiven = playerId => host.RevokeAdmin(playerId);

            Assert.That(TryPromote(client), Is.Null);

            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.Null);
            Assert.That(client.session.IsAdmin, Is.False);
        }

        // A null, garbage, a point off the curve, and one another admin has.
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void Key_That_Is_No_Use_Is_Ignored(int which)
        {
            var known = _proof.NewAdminKeys().publicKey;
            _admin.keys.Add(known);
            var offCurve = (byte[])known.Clone();
            offCurve[^1] ^= 1;
            var client = Join();
            host.GrantAdmin(client.session.PlayerId);

            // In place of the client, which hasn't read the ask yet.
            SendKey(1, new[] { null, new byte[32], offCurve, known }[which]);
            Frames(3);

            Assert.That(_admin.givers, Is.Empty);
            Assert.That(host.AdminKeyOf(client.session.PlayerId), Is.Null);
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        // The 32 bytes older versions kept, none, and noise.
        [TestCase(32)]
        [TestCase(0)]
        [TestCase(138)]
        public void Key_That_Can_Not_Be_Read_Is_A_Refused_Login(int length)
        {
            var client = Join();

            Assert.That(KeyLogin(client, Enumerable.Repeat((byte)5, length).ToArray()), Is.False);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        [Test]
        public void Admin_Nonce_Of_Another_Length_Is_Not_Answered()
        {
            var client = Join();
            var key = Promote(client);
            host.RevokeAdmin(client.session.PlayerId);
            Frames(2);
            _link.change = frame => frames.KindOf(frame) == NetMessageKind.AdminChallenge
                ? frames.Encode(NetMessageKind.AdminChallenge, new ChallengeMessage { nonce = new byte[48], salt = new byte[16] })
                : frame;

            Assert.That(KeyLogin(client, key), Is.False);
            Assert.That(_link.sent.Where(frame => frames.KindOf(frame) == NetMessageKind.AdminLogin), Is.Empty);

            // The next one is asked for as ever.
            _link.change = frame => frame;
            Assert.That(KeyLogin(client, key), Is.True);
        }

        [Test]
        public void Host_Without_An_Admin_Asks_For_No_Key()
        {
            var plain = new LoopbackListener();
            listener = plain;
            host.Listen(plain, new NetHostSettings());
            var client = Join();

            host.GrantAdmin(client.session.PlayerId);
            Frames(2);

            Assert.That(client.session.IsAdmin, Is.True);
            Assert.That(_link.sent.Where(frame => frames.KindOf(frame) == NetMessageKind.AdminKey), Is.Empty);
        }

        private byte[] Promote(Client client)
        {
            var key = TryPromote(client);
            Assert.That(key, Is.Not.Null);
            return key;
        }

        // The key the game got to keep, or null.
        private byte[] TryPromote(Client client)
        {
            byte[] key = null;
            void Keep(NetAdminState state) => key = state.key ?? key;
            client.session.AdminChanged += Keep;
            host.GrantAdmin(client.session.PlayerId);
            Frames(3);
            client.session.AdminChanged -= Keep;
            return key;
        }

        // Whether the host took it.
        private bool KeyLogin(Client client, byte[] key)
        {
            bool? answer = null;
            void Hear(NetAdminState state) => answer = state.isKeyLogin ? state.isAdmin : answer;
            client.session.AdminChanged += Hear;
            client.session.LoginAdminKey(key);
            Frames(4);
            client.session.AdminChanged -= Hear;
            Assert.That(answer, Is.Not.Null);
            return answer.Value;
        }

        private void SendKey(int ask, byte[] key)
        {
            _link.Send(frames.EncodePlain(NetMessageKind.AdminKey, new AdminKeyMessage { ask = ask, publicKey = key }));
        }

        private void SendKey(int ask)
        {
            SendKey(ask, _proof.NewAdminKeys().publicKey);
        }

        private bool IsKeyAnswer(byte[] frame)
        {
            return frames.KindOf(frame) == NetMessageKind.AdminKeyAnswer;
        }

        private byte[] KeyAnswer(int ask)
        {
            return frames.Encode(NetMessageKind.AdminKeyAnswer, new AdminKeyAnswerMessage { ask = ask, isStored = true });
        }

        private static bool Holds(byte[] frame, byte[] bytes)
        {
            return frame.AsSpan().IndexOf(bytes) >= 0;
        }
    }
}
