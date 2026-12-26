namespace Artmann.Net.Server
{
    // Every frame takes the same time, whatever the machine does. For repeatable frames in tests,
    // or to go as fast as the machine allows.
    public class SteppedClock : ServerClock
    {
        public const int FramesPerSecond = 32;

        private double _elapsed;

        public double Step { get; set; } = 1.0 / FramesPerSecond;

        public void Skip(double seconds)
        {
            _elapsed += seconds;
        }

        protected override double ReadElapsed()
        {
            _elapsed += Step;
            return _elapsed;
        }
    }
}
