namespace Artmann.Net.Tests
{
    // Whole sessions over encrypted links, and what a side that doesn't encrypt gets.
    public class SecureSessionTests : SessionTestBase
    {
        private readonly SecureKey _key = SecureKey.Create();
        private LoopbackListener _loopback;
        private byte[] _expectedServerKey;
        private SecureTransport _link;

        protected override string Password => "secret";

        protected override INetListener StartListener()
        {
            _loopback = new LoopbackListener();
            _expectedServerKey = null;
            return new SecureListener(_loopback, _key);
        }

        protected override ITransport OpenLink()
        {
            return _link = SecureTransport.Client(_loopback.Connect(), _expectedServerKey);
        }

        [Test]
        public void Client_Joins_And_Plays()
        {
            game.value = 5;
            var client = Join();

            client.session.Send(1, new byte[] { 3 });
            Frames(3);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(client.game.value, Is.EqualTo(8));
            Assert.That(client.game.log, Does.Contain("reply 1"));
            Assert.That(_link.ServerKey, Is.EqualTo(_key.PublicKey));
        }

        [Test]
        public void Two_Clients_Play()
        {
            var first = Join();
            var second = Join();

            first.session.Send(1, new byte[] { 4 });
            Frames(3);

            Assert.That(second.game.value, Is.EqualTo(4));
        }

        [Test]
        public void Wrong_Password_Is_Still_Told()
        {
            var client = Connect(password: "nope");
            FramesUntil(() => client.session.State == NetClientState.Refused);

            Assert.That(client.session.Refusal, Is.EqualTo(NetRefusal.WrongPassword));
        }

        [Test]
        public void Kicked_Player_Hears_Why()
        {
            var client = Join();
            var heard = NetDisconnectReason.Unknown;
            client.session.Disconnected += (_, reason, _) => heard = reason;

            host.Kick(client.session.PlayerId);
            Frames(2);

            Assert.That(heard, Is.EqualTo(NetDisconnectReason.Kicked));
        }

        [Test]
        public void Client_Leaves_A_Server_With_Another_Key()
        {
            _expectedServerKey = SecureKey.Create().PublicKey;
            var client = Connect();

            Frames(3);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(_link.IsServerKeyWrong, Is.True);
            Assert.That(host.ClientCount, Is.Zero);
        }

        // It waits for a challenge it can read, so it says nothing the host could close it for.
        [Test]
        public void Plain_Client_Is_Closed_On_The_Hello_Deadline()
        {
            var link = _loopback.Connect();
            var session = new ClientSession(new CounterGame());
            session.Connect(link, "Plain", Password);

            for (var i = 0; i < 12; i++)
            {
                Frame(1f);
                session.Update(1f);
            }

            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Plain_Client_That_Speaks_Is_Closed_At_Once()
        {
            var link = _loopback.Connect();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Plain")));

            Frame();

            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Encrypting_Client_Leaves_A_Plain_Host()
        {
            var plain = new LoopbackListener();
            host.Listen(plain, new NetHostSettings { password = Password });
            var link = SecureTransport.Client(plain.Connect(), null);
            var session = new ClientSession(new CounterGame());
            session.Connect(link, "Client", Password);

            for (var i = 0; i < 3; i++)
            {
                Frame();
                session.Update(0f);
            }

            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(link.IsConnected, Is.False);
            Assert.That(link.IsServerKeyWrong, Is.False);
            Assert.That(host.ClientCount, Is.Zero);
        }
    }
}
