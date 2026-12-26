using System.Diagnostics;

namespace Artmann.Net.Server
{
    // Runs the game's frames until Stop or an error.
    public class ServerLoop
    {
        // A crash saves here, next to the real saves, since the world may be broken.
        public const string CrashSlot = "crash";

        // The game ticks by the clock, not by frames. Frames only set how soon a player's
        // command is seen.
        public const int FramesPerSecond = 30;

        private readonly IServerGame _game;
        private readonly MainThread _mainThread;
        private readonly ServerClock _clock;
        private readonly ILogger _logger;

        // Set from other threads too (Ctrl+C).
        private volatile bool _isStopping;

        public ServerLoop(IServerGame game, MainThread mainThread, ServerClock clock, ILogger logger)
        {
            _game = game;
            _mainThread = mainThread;
            _clock = clock;
            _logger = logger;
        }

        public MainThread MainThread => _mainThread;

        // After a crash: whether the world made it into the crash slot.
        public bool IsCrashSaved { get; private set; }

        public void Stop()
        {
            _isStopping = true;
        }

        // True when stopped, false when a frame broke.
        public bool Run()
        {
            // Booting and loading are not play time.
            _clock.NextFrame();

            try
            {
                while (!_isStopping)
                {
                    var start = Stopwatch.GetTimestamp();
                    Frame();
                    SleepUntilNextFrame(start);
                }

                return true;
            }
            catch (Exception e)
            {
                _logger.Log(LogLevel.Error, $"The server crashed: {e}");
                SaveAfterCrash();
                return false;
            }
        }

        public void Frame()
        {
            _clock.NextFrame();
            _mainThread.Pump();
            _game.Frame(_clock.UnscaledDeltaTime);
        }

        private static void SleepUntilNextFrame(long start)
        {
            var left = TimeSpan.FromSeconds(1.0 / FramesPerSecond) - Stopwatch.GetElapsedTime(start);
            if (left > TimeSpan.Zero)
            {
                Thread.Sleep(left);
            }
        }

        private void SaveAfterCrash()
        {
            try
            {
                IsCrashSaved = _game.Save(CrashSlot);
            }
            catch (Exception e)
            {
                _logger.Log(LogLevel.Error, $"Could not save after the crash: {e}");
            }
        }
    }
}
