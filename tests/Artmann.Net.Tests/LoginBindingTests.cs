namespace Artmann.Net.Tests
{
    // A login is proven for one connection: not for a second one, and not through someone between the two ends.
    public class LoginBindingTests : SessionTestBase
    {
        private const string JoinPassword = "secret";

        private static readonly (byte[] privateKey, byte[] publicKey) Known = new PasswordProof().NewAdminKeys();

        private readonly PasswordProof _proof = new();
        private readonly KeyAdmin _admin = new();
        private LoopbackListener _loopback;
        private bool _isSecure;
        private string _password;
        private Relay _relay;
        private Func<ITransport, ITransport> _wrap;

        protected override string Password => _password;
        protected override string AdminPassword => "boss";
        protected override INetAdmin Admin => _admin;

        [SetUp]
        public void Reset()
        {
            _admin.keys.Clear();
            _admin.keys.Add(Known.publicKey);
            _relay = null;
            _wrap = link => link;
        }

        protected override INetListener StartListener()
        {
            _loopback = new LoopbackListener();
            return _isSecure ? new SecureListener(_loopback, SecureKey.Create()) : _loopback;
        }

        protected override ITransport OpenLink()
        {
            return _wrap(_relay != null ? _relay.Connect() : HostLink());
        }

        protected override void WaitForNetwork()
        {
            _relay?.Pump();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Every_Login_Works_On_An_Honest_Link(bool isSecure)
        {
            Start(isSecure, JoinPassword);

            Assert.That(PasswordLogin(Join()), Is.True);
            Assert.That(KeyLogin(Join()), Is.True);
        }

        // The control: with nothing encrypted the relay carries every login, so it is the binding that stops it.
        [TestCase(false)]
        [TestCase(true)]
        public void Join_Password_Does_Not_Go_Through_A_Relay(bool isSecure)
        {
            Start(isSecure, JoinPassword);
            _relay = new Relay(HostLink, isSecure);

            var client = Connect();
            FramesUntil(() => client.session.State is NetClientState.Refused or NetClientState.Ready);

            Assert.That(client.session.State, Is.EqualTo(isSecure ? NetClientState.Refused : NetClientState.Ready));
            Assert.That(client.session.Refusal, Is.EqualTo(isSecure ? NetRefusal.WrongPassword : NetRefusal.None));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Admin_Logins_Do_Not_Go_Through_A_Relay(bool isSecure)
        {
            Start(isSecure, null);
            _relay = new Relay(HostLink, isSecure);
            var client = Join();

            Assert.That(KeyLogin(client), Is.EqualTo(!isSecure));
            host.RevokeAdmin(client.session.PlayerId);
            Assert.That(PasswordLogin(client), Is.EqualTo(!isSecure));
        }

        // Only one end's link is encrypted, simulated: a real pair would not even talk.
        [TestCase(false)]
        [TestCase(true)]
        public void Ends_That_Disagree_On_The_Encryption_Refuse_Every_Login(bool isHostSecure)
        {
            Start(isHostSecure, null);
            _wrap = link => new WireLink(link) { binding = () => isHostSecure ? null : new byte[32] };
            var client = Join();
            Assert.That(KeyLogin(client), Is.False);
            Assert.That(PasswordLogin(client), Is.False);

            Start(isHostSecure, JoinPassword);
            var joiner = Connect();
            FramesUntil(() => joiner.session.State == NetClientState.Refused);
            Assert.That(joiner.session.Refusal, Is.EqualTo(NetRefusal.WrongPassword));
        }

        // First another connection's nonce and binding, then the right nonce with a wrong binding only.
        [Test]
        public void Signature_For_Another_Connection_Is_Refused()
        {
            Start(true, null);
            var first = JoinByHand();
            var second = JoinByHand();
            var firstNonce = AskChallenge(first);

            AskChallenge(second);
            Assert.That(Login(second, firstNonce, first.ChannelBinding), Is.False);
            Assert.That(Login(second, AskChallenge(second), first.ChannelBinding), Is.False);
            Assert.That(Login(second, AskChallenge(second), null), Is.False);
            var nonce = AskChallenge(second);
            Assert.That(Login(second, nonce, second.ChannelBinding), Is.True);

            // Nor twice on the same one.
            host.RevokeAdmin(2);
            Assert.That(Login(second, nonce, second.ChannelBinding), Is.False);
        }

        // Nothing comes off an encrypted link before the handshake, so the hello always has a binding to use.
        [Test]
        public void Challenge_Comes_When_The_Link_Has_Its_Binding()
        {
            Start(true, JoinPassword);
            var link = SecureTransport.Client(HostLoopback(), null);
            var bindings = new List<byte[]>();
            var wire = new WireLink(link);
            wire.change = frame =>
            {
                bindings.Add(link.ChannelBinding);
                return frame;
            };
            var session = new ClientSession(new CounterGame());
            session.Connect(wire, "Client", JoinPassword);
            session.Update(0f);
            Assert.That(link.ChannelBinding, Is.Null);
            Assert.That(wire.sent, Is.Empty);

            Frame();
            session.Update(0f);

            Assert.That(frames.KindOf(wire.received[0]), Is.EqualTo(NetMessageKind.Challenge));
            Assert.That(bindings[0], Has.Length.EqualTo(32));
            Assert.That(frames.KindOf(wire.sent.Single()), Is.EqualTo(NetMessageKind.Hello));
            session.Disconnect();
        }

        private void Start(bool isSecure, string password)
        {
            _isSecure = isSecure;
            _password = password;
            Listen(new NetLimits());
        }

        private LoopbackTransport HostLoopback()
        {
            return _loopback.Connect();
        }

        private ITransport HostLink()
        {
            return _isSecure ? SecureTransport.Client(HostLoopback(), null) : HostLoopback();
        }

        private bool PasswordLogin(Client client)
        {
            return Answer(client, () => client.session.LoginAdmin(AdminPassword), state => state.isPasswordLogin);
        }

        private bool KeyLogin(Client client)
        {
            return Answer(client, () => client.session.LoginAdminKey(Known.privateKey), state => state.isKeyLogin);
        }

        private bool Answer(Client client, Action login, Func<NetAdminState, bool> isAnswer)
        {
            bool? answer = null;
            void Hear(NetAdminState state) => answer = isAnswer(state) ? state.isAdmin : answer;
            client.session.AdminChanged += Hear;
            login();
            FramesUntil(() => answer != null);
            client.session.AdminChanged -= Hear;
            Assert.That(answer, Is.Not.Null);
            return answer.Value;
        }

        private ITransport JoinByHand()
        {
            var link = OpenLink();
            Frame();
            Received(link, NetMessageKind.Challenge);
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("By hand")));
            Frame();
            return link;
        }

        private byte[] AskChallenge(ITransport link)
        {
            link.Send(frames.EncodePlain(NetMessageKind.AdminChallengeRequest, 0));
            Frame();
            return frames.Decode<ChallengeMessage>(Received(link, NetMessageKind.AdminChallenge).Single()).nonce;
        }

        private bool Login(ITransport link, byte[] nonce, byte[] binding)
        {
            Assert.That(_proof.TrySignAdmin(Known.privateKey, nonce, binding, out var publicKey, out var signature), Is.True);
            link.Send(frames.EncodePlain(NetMessageKind.AdminLogin, new AdminLoginMessage { proof = signature, isKey = true, publicKey = publicKey }));
            Frame();
            return frames.Decode<AdminStateMessage>(Received(link, NetMessageKind.AdminState).Last()).isAdmin;
        }

        // Someone between the players and the host, with a connection to each: reads all of it, and passes it on.
        private class Relay
        {
            private readonly Func<ITransport> _openHostLink;
            private readonly bool _isSecure;
            private readonly LoopbackListener _loopback = new();
            private readonly INetListener _listener;
            private readonly List<(ITransport player, ITransport host)> _pairs = new();

            public Relay(Func<ITransport> openHostLink, bool isSecure)
            {
                _openHostLink = openHostLink;
                _isSecure = isSecure;
                _listener = isSecure ? new SecureListener(_loopback, SecureKey.Create()) : _loopback;
            }

            public ITransport Connect()
            {
                var link = _loopback.Connect();
                return _isSecure ? SecureTransport.Client(link, null) : link;
            }

            public void Pump()
            {
                _listener.Poll();
                while (_listener.TryAccept(out var player))
                {
                    _pairs.Add((player, _openHostLink()));
                }

                foreach (var (player, host) in _pairs)
                {
                    Pass(player, host);
                    Pass(host, player);
                }
            }

            private static void Pass(ITransport from, ITransport to)
            {
                while (from.TryReceive(out var frame))
                {
                    to.Send(frame);
                }
            }
        }
    }
}
