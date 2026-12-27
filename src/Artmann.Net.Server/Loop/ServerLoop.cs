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
        private readonly ServerClock _clock;
        private readonly ILogger _logger;

        // Set from other threads too (Ctrl+C).
        private volatile bool _isStopping;

        public ServerLoop(IServerGame game, MainThread mainThread, ServerClock clock, ILogger logger)
        {
            _game = game;
            MainThread = mainThread;
            _clock = clock;
            _logger = logger;
        }

        public MainThread MainThread { get; }

        // After a crash: whether the world made it into the crash slot.
        public bool IsCrashSaved { get; private set; }

        // Stop was asked for, or a frame broke: the world is saved next, so nothing more should change it.
        public bool IsStopping => _isStopping;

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
                _isStopping = true;
                SaveAfterCrash();
                return false;
            }
        }

        public void Frame()
        {
            _clock.NextFrame();
            MainThread.Pump();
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

            // No Pump comes to throw these.
            while (MainThread.TakeFailure() is { } failure)
            {
                _logger.Log(LogLevel.Error, $"Work that ran during the save after the crash failed: {failure}");
            }
        }
    }
}
