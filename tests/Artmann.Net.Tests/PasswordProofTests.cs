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
