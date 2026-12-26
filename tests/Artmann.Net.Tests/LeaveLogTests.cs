namespace Artmann.Net.Tests
{
    // The host logs why a player's link closed, when the player said why.
    public class LeaveLogTests : SessionTestBase, ILogger
    {
        private readonly List<string> _lines = new();

        protected override ILogger Logger => this;

        [SetUp]
        public void ClearLines()
        {
            _lines.Clear();
        }

        [Test]
        public void Player_Out_Of_Sync_Is_Logged_With_The_Reason()
        {
            var client = Join();
            client.game.failsUpdates = true;

            game.value = 5;
            Frames(3);

            Assert.That(_lines, Is.EqualTo(new[] { "Info Client left: OutOfSync" }));
        }

        [Test]
        public void Player_Who_Leaves_Without_A_Reason_Is_Not_Logged()
        {
            var client = Join();

            client.session.Disconnect();
            Frames(3);

            Assert.That(_lines, Is.Empty);
        }

        [Test]
        public void Link_That_Never_Joined_Is_Not_Logged()
        {
            var link = OpenLink();
            Frame();

            link.Close(NetDisconnectReason.OutOfSync);
            Frames(3);

            Assert.That(_lines, Is.Empty);
        }

        public void Log(LogLevel level, string message)
        {
            _lines.Add($"{level} {message}");
        }
    }
}
