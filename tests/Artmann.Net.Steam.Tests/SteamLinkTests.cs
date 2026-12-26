using Steamworks;

namespace Artmann.Net.Steam.Tests
{
    // A link with its calls to Steam replaced, so what it does with Steam's answers runs without a Steam client.
    public class SteamLinkTests
    {
        private const int OneMegabyte = 1024 * 1024;

        // The first frame byte of a whole message (MessageSplitter).
        private static readonly byte[] WholeFrame = { 0, 7 };

        private FakeLink _link;

        [SetUp]
        public void Open()
        {
            _link = new FakeLink();
        }

        // Closing here would lose the reason, which comes with the connection's state.
        [Test]
        public void Send_To_A_Far_End_That_Closed_Keeps_Its_Reason()
        {
            _link.answer = EResult.k_EResultNoConnection;
            _link.Send(new byte[10]);
            _link.Send(new byte[10]);

            Assert.That(_link.IsConnected, Is.True);
            Assert.That(_link.sent, Is.EqualTo(1));

            _link.MarkDisconnected(1001);

            Assert.That(_link.IsConnected, Is.False);
            Assert.That(_link.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Kicked));
        }

        [Test]
        public void Send_That_Fails_Another_Way_Closes_The_Link()
        {
            _link.answer = EResult.k_EResultInvalidParam;

            _link.Send(new byte[10]);

            Assert.That(_link.IsConnected, Is.False);
        }

        [Test]
        public void World_Larger_Than_The_Room_Waits_Its_Turn()
        {
            _link.answer = EResult.k_EResultLimitExceeded;
            for (var i = 0; i < 100; i++)
            {
                _link.Send(new byte[OneMegabyte]);
            }

            Assert.That(_link.IsConnected, Is.True);

            _link.answer = EResult.k_EResultOK;
            _link.Flush();

            Assert.That(_link.BytesSent, Is.GreaterThan(100L * OneMegabyte));
        }

        [Test]
        public void Backlog_Over_The_World_Limit_Closes_The_Link()
        {
            _link = new FakeLink(maxWorldBytes: OneMegabyte) { answer = EResult.k_EResultLimitExceeded };

            for (var i = 0; i < 70; i++)
            {
                _link.Send(new byte[OneMegabyte]);
            }

            Assert.That(_link.IsConnected, Is.False);
        }

        [Test]
        public void Backlog_Nobody_Takes_Closes_The_Link()
        {
            _link.now = 1000;
            _link.answer = EResult.k_EResultLimitExceeded;
            _link.Send(new byte[10]);

            _link.now += SteamLink.StallMs;
            _link.Flush();
            Assert.That(_link.IsConnected, Is.True);

            _link.now++;
            _link.Flush();
            Assert.That(_link.IsConnected, Is.False);
        }

        [Test]
        public void Nothing_Behind_A_Bad_Frame_Is_Read()
        {
            _link.OnFrame(new byte[] { 9, 1 }, 2);
            _link.OnFrame(WholeFrame, WholeFrame.Length);

            Assert.That(_link.IsConnected, Is.False);
            Assert.That(_link.TryReceive(out _), Is.False);
        }

        // A stopping host closes its listen socket next, which ends links that still wait.
        [TestCase(NetDisconnectReason.HostClosed, false)]
        [TestCase(NetDisconnectReason.LobbyClosed, false)]
        [TestCase(NetDisconnectReason.Unknown, true)]
        [TestCase(NetDisconnectReason.Kicked, true)]
        public void Only_A_Stopping_Host_Closes_Without_Waiting(NetDisconnectReason reason, bool lingers)
        {
            _link.Close(reason);

            Assert.That(_link.lingered, Is.EqualTo(lingers));
        }

        [Test]
        public void Without_Steam_Start_And_Connect_Say_No()
        {
            var listener = new SteamListener();
            var connector = new SteamConnector();

            Assert.That(listener.Start(), Is.False);
            Assert.That(connector.Connect(76561198000000101), Is.False);
            Assert.That(connector.IsConnected, Is.False);
            Assert.DoesNotThrow(listener.Stop);
            Assert.DoesNotThrow(() => connector.Close());
        }

        [Test]
        public void Close_After_Steam_Shut_Down_Does_Not_Throw()
        {
            var link = new SteamLink(default, 76561198000000101, 1024);

            Assert.DoesNotThrow(() => link.Close());
            Assert.That(link.IsConnected, Is.False);
        }

        private sealed class FakeLink : SteamLink
        {
            public EResult answer = EResult.k_EResultOK;
            public long now;
            public int sent;
            public bool? lingered;

            public FakeLink(int maxWorldBytes = PartAssembly.MaxBytes)
                : base(default, 76561198000000101, 1024, maxWorldBytes)
            {
            }

            protected override long NowMs => now;

            protected override EResult SendToSteam(byte[] buffer, int length)
            {
                sent++;
                return answer;
            }

            protected override void CloseInSteam(int code, bool linger)
            {
                lingered = linger;
            }
        }
    }
}
