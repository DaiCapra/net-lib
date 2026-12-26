namespace Artmann.Net.LiteNet.Tests
{
    public class SendWatchTests
    {
        private const int MaxQueued = 1000;

        private SendWatch _watch;

        [SetUp]
        public void StartEmpty()
        {
            _watch = new SendWatch(MaxQueued);
            _watch.Look(0, 0);
        }

        [Test]
        public void Queue_That_Only_Grows_Is_Stuck_After_The_Stall_Time()
        {
            _watch.Sent(10);

            Assert.That(_watch.Look(10, SendWatch.StallMs), Is.False);
            _watch.Sent(20);
            Assert.That(_watch.Look(20, SendWatch.StallMs + 1), Is.True);
        }

        // It grows, but some of it goes out: a slow line.
        [Test]
        public void Queue_Taken_Slowly_Is_Not_Stuck()
        {
            var isStuck = false;
            for (var i = 1; i <= 10; i++)
            {
                _watch.Sent(i * 10);
                isStuck |= _watch.Look(i * 10 - 1, i * (SendWatch.StallMs / 2));
            }

            Assert.That(isStuck, Is.False);
        }

        [Test]
        public void Queue_Over_The_Most_Is_Stuck_At_Once()
        {
            Assert.That(_watch.Look(MaxQueued, 1), Is.False);
            Assert.That(_watch.Look(MaxQueued + 1, 2), Is.True);
        }

        [Test]
        public void Quiet_Link_Is_Never_Stuck()
        {
            Assert.That(_watch.Look(0, 10L * SendWatch.StallMs), Is.False);
        }
    }
}
