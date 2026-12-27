using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net.Tests
{
    // The password is proven with a challenge and never sent.
    public class PasswordProofTests : SessionTestBase
    {
        protected override string Password => "secret";

        private readonly List<byte[]> _sentByClients = new();

        protected override ITransport OpenLink()
        {
            return new RecordingLink(base.OpenLink(), _sentByClients);
        }

        [Test]
        public void Password_Never_Crosses_The_Link()
        {
            _sentByClients.Clear();

            Join();

            var password = Encoding.UTF8.GetBytes(Password);
            Assert.That(_sentByClients, Is.Not.Empty);
            foreach (var frame in _sentByClients)
            {
                Assert.That(frame.AsSpan().IndexOf(password), Is.EqualTo(-1));
            }
        }

        [Test]
        public void Captured_Hello_Is_Refused_On_A_New_Link()
        {
            _sentByClients.Clear();
            Join();
            var capturedHello = _sentByClients.Find(frame => frames.KindOf(frame) == NetMessageKind.Hello);
            Assert.That(capturedHello, Is.Not.Null);
            var playersBefore = host.Players.Count;

            var link = OpenLink();
            Frames(1);
            link.Send(capturedHello);
            Frames(3);

            Assert.That(host.Players.Count, Is.EqualTo(playersBefore));
            Assert.That(RefusalOn(link), Is.EqualTo(NetRefusal.WrongPassword));
        }

        [Test]
        public void Hello_Without_Proof_Is_Refused()
        {
            var link = OpenLink();
            Frames(1);
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("No proof")));
            Frames(3);

            Assert.That(host.Players.Count, Is.EqualTo(1));
            Assert.That(RefusalOn(link), Is.EqualTo(NetRefusal.WrongPassword));
        }

        // As versions up to 18 proved it: the nonce alone. Their own hello is told the version, not the password.
        [TestCase(NetProtocol.Version, NetRefusal.WrongPassword)]
        [TestCase(18, NetRefusal.VersionMismatch)]
        public void Old_Proof_Is_Refused(int protocol, NetRefusal refusal)
        {
            var proof = new PasswordProof();
            var link = OpenLink();
            Frames(1);
            var challenge = frames.Decode<ChallengeMessage>(Received(link, NetMessageKind.Challenge).Single());
            var hello = Hello("Old", HMACSHA256.HashData(proof.KeyOf(Password, challenge.salt), challenge.nonce));
            hello.protocol = protocol;

            link.Send(frames.EncodePlain(NetMessageKind.Hello, hello));
            Frames(2);

            Assert.That(RefusalOn(link), Is.EqualTo(refusal));
        }

        // Three purposes, two bindings: no proof passes for another.
        [Test]
        public void Proofs_Are_Of_The_Purpose_The_Nonce_And_The_Binding()
        {
            var proof = new PasswordProof();
            var key = new byte[32];
            var nonce = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
            var binding = Enumerable.Repeat((byte)7, 32).ToArray();

            Assert.That(proof.JoinProofOf(key, nonce, null), Is.EqualTo(Mac(key, "Artmann.Net join 2", nonce)));
            Assert.That(proof.JoinProofOf(key, nonce, binding), Is.EqualTo(Mac(key, "Artmann.Net join 2", [.. nonce, .. binding])));
            Assert.That(proof.AdminProofOf(key, nonce, null), Is.EqualTo(Mac(key, "Artmann.Net admin password 2", nonce)));
            Assert.That(proof.AdminProofOf(key, nonce, binding), Is.EqualTo(Mac(key, "Artmann.Net admin password 2", [.. nonce, .. binding])));

            var (privateKey, publicKey) = proof.NewAdminKeys();
            Assert.That(proof.TrySignAdmin(privateKey, nonce, binding, out var own, out var signature), Is.True);
            Assert.That(own, Is.EqualTo(publicKey));
            using var pair = ECDsa.Create();
            pair.ImportPkcs8PrivateKey(privateKey, out _);
            byte[] signed = [.. "Artmann.Net admin key 2"u8, .. nonce, .. binding];
            Assert.That(pair.VerifyData(signed, signature, HashAlgorithmName.SHA256), Is.True);
        }

        [Test]
        public void Signature_Is_Good_For_Its_Key_Nonce_And_Binding_Only()
        {
            var proof = new PasswordProof();
            var (privateKey, publicKey) = proof.NewAdminKeys();
            var nonce = proof.NewRandom();
            var binding = new byte[32];
            proof.TrySignAdmin(privateKey, nonce, binding, out _, out var signature);

            Assert.That(proof.IsSignedByAdmin(publicKey, signature, nonce, binding), Is.True);
            Assert.That(proof.IsSignedByAdmin(proof.NewAdminKeys().publicKey, signature, nonce, binding), Is.False);
            Assert.That(proof.IsSignedByAdmin(publicKey, signature, proof.NewRandom(), binding), Is.False);
            Assert.That(proof.IsSignedByAdmin(publicKey, signature, nonce, proof.NewRandom()), Is.False);
            Assert.That(proof.IsSignedByAdmin(publicKey, signature, nonce, null), Is.False);
            Assert.That(proof.IsSignedByAdmin(publicKey, signature[1..], nonce, binding), Is.False);
            Assert.That(proof.IsSignedByAdmin(publicKey, null, nonce, binding), Is.False);
            Assert.That(proof.IsSignedByAdmin(null, signature, nonce, binding), Is.False);
            Assert.That(proof.IsSignedByAdmin(new byte[65], signature, nonce, binding), Is.False);
        }

        // Of another curve, with a byte too many, and what older versions stored.
        [Test]
        public void Bytes_That_Are_No_Private_Key_Sign_Nothing()
        {
            var proof = new PasswordProof();
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            var bad = new[] { null, [], new byte[32], proof.NewRandom(), other.ExportPkcs8PrivateKey(), [.. proof.NewAdminKeys().privateKey, 0] };

            foreach (var key in bad)
            {
                Assert.That(proof.TrySignAdmin(key, proof.NewRandom(), null, out var publicKey, out var signature), Is.False);
                Assert.That(publicKey, Is.Null);
                Assert.That(signature, Is.Null);
            }
        }

        [TestCase(0)]
        [TestCase(15)]
        [TestCase(17)]
        [TestCase(1000)]
        public void Nonce_Of_Another_Length_Is_Not_Answered(int length)
        {
            var link = new WireLink(OpenLink())
            {
                change = frame => frames.KindOf(frame) == NetMessageKind.Challenge
                    ? frames.Encode(NetMessageKind.Challenge, new ChallengeMessage { nonce = new byte[length], salt = new byte[16] })
                    : frame,
            };
            var session = new ClientSession(new CounterGame());
            session.Connect(link, "Client", Password);

            Frame();
            session.Update(0f);

            Assert.That(link.sent, Is.Empty);
            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        [Test]
        public void Host_Without_Password_Takes_Any_Client()
        {
            var open = new LoopbackListener();
            host.Listen(open, new NetHostSettings { hostName = "Host" });

            var link = open.Connect();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Open")));
            Frames(3);

            Assert.That(host.Players.Count, Is.EqualTo(2));
        }

        private static byte[] Mac(byte[] key, string purpose, byte[] rest)
        {
            byte[] text = [.. Encoding.ASCII.GetBytes(purpose), .. rest];
            return HMACSHA256.HashData(key, text);
        }

        // The refusal the host sent on this link.
        private NetRefusal RefusalOn(ITransport link)
        {
            var refused = Received(link, NetMessageKind.Refused).Single();
            return (NetRefusal)frames.Decode<RefusedMessage>(refused).reason;
        }

        // Keeps a copy of everything sent through it.
        private class RecordingLink : ITransport
        {
            private readonly ITransport _inner;
            private readonly List<byte[]> _sent;

            public RecordingLink(ITransport inner, List<byte[]> sent)
            {
                _inner = inner;
                _sent = sent;
            }

            public bool IsConnected => _inner.IsConnected;

            public string Address => _inner.Address;

            public void Send(byte[] message)
            {
                _sent.Add(message);
                _inner.Send(message);
            }

            public bool TryReceive(out byte[] message)
            {
                return _inner.TryReceive(out message);
            }

            public NetDisconnectReason RemoteCloseReason => NetDisconnectReason.Unknown;

            public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
            {
                _inner.Close();
            }
        }
    }
}
