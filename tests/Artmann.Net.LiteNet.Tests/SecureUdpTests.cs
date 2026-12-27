using Artmann.Net.Tests;

namespace Artmann.Net.LiteNet.Tests
{
    // The session over encrypted links on real UDP sockets on localhost.
    public class SecureUdpTests : SessionTestBase
    {
        private const string Key = "counter";

        // The kind byte the session puts before a game's message.
        private const int KindBytes = 1;

        private readonly SecureKey _serverKey = SecureKey.Create();
        private NetLimits _limits;
        private LiteNetListener _udp;
        private SecureTransport _link;

        protected override string Password => "secret";

        protected override INetListener StartListener()
        {
            _udp = new LiteNetListener(Key, _limits, SecureTransport.Overhead);
            Assert.That(_udp.Start(0, localOnly: true), Is.True, "could not open a UDP port");
            return new SecureListener(_udp, _serverKey);
        }

        protected override ITransport OpenLink()
        {
            var connector = new LiteNetConnector(Key, _limits, SecureTransport.Overhead);
            connector.Connect("127.0.0.1", _udp.Port);
            return _link = SecureTransport.Client(connector, _serverKey.PublicKey);
        }

        protected override void WaitForNetwork()
        {
            Thread.Sleep(2);
        }

        [TearDown]
        public void KeepTheDefaults()
        {
            _limits = null;
        }

        [Test]
        public void Client_Joins_And_Its_Command_Is_Answered()
        {
            game.value = 5;
            var client = Join();
            Assert.That(client.game.value, Is.EqualTo(5));

            client.session.Send(1, new byte[] { 3 });
            FramesUntil(() => client.game.log.Contains("reply 1"));

            Assert.That(client.game.log, Is.EqualTo(new[] { "snapshot 5", "update 8", "reply 1" }));
            Assert.That(_link.IsSecured, Is.True);
        }

        // In one frame of the link, and in more.
        [TestCase(4 * 1024)]
        [TestCase(ChannelStripes.FrameBytes * 2)]
        public void Largest_Messages_Get_Through(int maxBytes)
        {
            _limits = new NetLimits { maxClientMessageBytes = maxBytes, maxHostMessageBytes = maxBytes };
            Listen(_limits);
            var client = Join();
            var largest = new byte[maxBytes - KindBytes];
            largest[0] = 7;

            client.session.SendMessage(largest);
            host.SendAll(largest);
            FramesUntil(() => game.log.Count > 0 && client.game.log.Contains("message 7"));

            Assert.That(game.log, Is.EqualTo(new[] { $"message {client.session.PlayerId}:7" }));
            Assert.That(client.game.log, Does.Contain("message 7"));
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));
        }

        [Test]
        public void Message_Over_The_Limit_Still_Closes_The_Link()
        {
            _limits = new NetLimits { maxClientMessageBytes = 4 * 1024 };
            Listen(_limits);
            var client = Join();

            client.session.SendMessage(new byte[_limits.maxClientMessageBytes - KindBytes + 1]);
            FramesUntil(() => client.session.State == NetClientState.Disconnected);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(game.log, Is.Empty);
        }
    }
}
