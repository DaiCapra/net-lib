using System.Diagnostics;

namespace Artmann.Net.Server
{
    // Real time, fixed for the length of a frame.
    public class ServerClock
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();

        private double _now;

        public int FrameCount { get; private set; }

        // A float of seconds loses frame precision after a few days of uptime. PreciseTime doesn't.
        public float Time => (float)_now;
        public double PreciseTime => _now;
        public float UnscaledDeltaTime { get; private set; }

        public void NextFrame()
        {
            var now = ReadElapsed();
            UnscaledDeltaTime = (float)(now - _now);
            _now = now;
            FrameCount++;
        }

        // Exclude time spent outside the loop from the next simulation frame.
        public void Rebase()
        {
            _now = ReadElapsed();
            UnscaledDeltaTime = 0f;
        }

        protected virtual double ReadElapsed()
        {
            return _watch.Elapsed.TotalSeconds;
        }
    }
}
