using Artmann.Net.Tests;

namespace Artmann.Net.LiteNet.Tests
{
    // The same session over real UDP sockets on localhost (LiteNetLib).
    public class UdpSessionTests : SessionTestBase
    {
        private const string Key = "counter";

        private string _clientKey;

        [SetUp]
        public void UseTheHostsKey()
        {
            _clientKey = Key;
        }

        protected override INetListener StartListener()
        {
            var udp = new LiteNetListener(Key);
            Assert.That(udp.Start(0, localOnly: true), Is.True, "could not open a UDP port");
            return udp;
        }

        protected override ITransport OpenLink()
        {
            var connector = new LiteNetConnector(_clientKey);
            connector.Connect("127.0.0.1", ((LiteNetListener)listener).Port);
            return connector;
        }

        protected override void WaitForNetwork()
        {
            Thread.Sleep(2);
        }

        [Test]
        public void Client_Joins_And_Gets_Updates()
        {
            game.value = 3;
            var client = Join();
            Assert.That(client.game.value, Is.EqualTo(3));

            game.value = 8;
            FramesUntil(() => client.game.value == 8);

            Assert.That(client.game.log, Is.EqualTo(new[] { "snapshot 3", "update 8" }));
        }

        [Test]
        public void Other_Key_Is_Turned_Away()
        {
            _clientKey = "other";

            var client = Connect();
            FramesUntil(() => client.session.State == NetClientState.Disconnected);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(host.Players.Count, Is.EqualTo(1));
        }
    }
}
