namespace Artmann.Net.Tests
{
    // One world goes out at a time, and a client can't keep the others waiting by taking it slowly.
    public class WorldUploadTests : SessionTestBase
    {
        private const float IdleTimeout = 10f;

        [SetUp]
        public void SetLimits()
        {
            Listen(new NetLimits { snapshotIdleTimeoutSeconds = IdleTimeout, minSnapshotBytesPerSecond = 1 });
        }

        [Test]
        public void Next_Player_Waits_For_The_Upload_Slot()
        {
            var link = JoinByHand();
            var waiting = Connect();
            Frames(5);
            Assert.That(waiting.session.State, Is.EqualTo(NetClientState.Downloading));
            Assert.That(waiting.session.IsSnapshotQueued, Is.True);

            Progress(link, sizeof(int));
            Frames(2);

            Assert.That(waiting.session.State, Is.EqualTo(NetClientState.Ready));
        }

        [Test]
        public void Download_Without_Progress_Is_Closed()
        {
            var link = JoinByHand();

            Frame(IdleTimeout - 1f);
            Assert.That(link.IsConnected, Is.True);

            Frame(1f);
            Assert.That(link.IsConnected, Is.False);
        }

        // Each byte ends the silence, but the world falls ever further behind the rate.
        [Test]
        public void Download_Slower_Than_The_Set_Rate_Is_Closed()
        {
            var link = JoinByHand();

            Progress(link, 1);
            Frame(6f);
            Assert.That(link.IsConnected, Is.True);

            Progress(link, 2);
            Frame(6f);
            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Progress_Read_After_A_Long_Host_Frame_Counts()
        {
            Listen(new NetLimits { snapshotIdleTimeoutSeconds = IdleTimeout, minSnapshotBytesPerSecond = 0 });
            var link = JoinByHand();

            Progress(link, 1);
            Frame(IdleTimeout * 2f);

            Assert.That(link.IsConnected, Is.True);
        }

        // A player whose world is on its way, and who says nothing of it by itself.
        private ITransport JoinByHand()
        {
            var link = OpenLink();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Slow")));
            Frame();
            return link;
        }

        private void Progress(ITransport link, int received)
        {
            link.Send(frames.EncodePlain(NetMessageKind.SnapshotProgress, received));
        }
    }
}
