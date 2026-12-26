namespace Artmann.Net.Server.Tests
{
    public class LoopClockTests
    {
        [Test]
        public void Precise_Time_Still_Moves_After_Weeks()
        {
            var clock = new SteppedClock();
            clock.Skip(TimeSpan.FromDays(30).TotalSeconds);
            clock.NextFrame();
            var before = clock.PreciseTime;

            clock.NextFrame();

            Assert.That(clock.PreciseTime - before, Is.EqualTo(clock.Step).Within(1e-6));
        }
    }
}
