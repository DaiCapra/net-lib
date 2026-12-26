using Artmann.Net.LiteNet;

namespace Artmann.Net.Server
{
    // One run of a server: listen for the game's open world, run frames until stopped, then save
    // and close. Stop is safe from any thread (a signal handler).
    public class DedicatedServer : IDisposable
    {
        // Windows ends a closing console a few seconds after asking, saved or not.
        private const int MaxShutdownWaitMs = 4500;

        private readonly IServerGame _game;
        private readonly ServerSetup _setup;
        private readonly ServerLoop _loop;
        private readonly EmptyServerPause _emptyPause;
        private readonly ILogger _logger;
        private readonly ManualResetEventSlim _ended = new();
        private LiteNetListener? _listener;

        public DedicatedServer(IServerGame game, ServerSetup setup, ILogger logger)
            : this(game, setup, new ServerLoop(game, new MainThread(), new ServerClock(), logger), logger)
        {
        }

        // For a game that needs the clock or the main thread itself, or runs frames without a server.
        public DedicatedServer(IServerGame game, ServerSetup setup, ServerLoop loop, ILogger logger)
        {
            _game = game;
            _setup = setup;
            _loop = loop;
            _logger = logger;
            Admin = new ServerAdmin(game, setup, loop, () => Port, logger);
            Channel = new AdminChannel(Admin, loop.MainThread, logger);
            Console = new ServerConsole(game, Admin, new CompletionLists(game.Session, setup.bans, setup.admins), loop.MainThread, logger);
            _emptyPause = new EmptyServerPause(game, setup.config, logger);
            _ = new PlayerLog(game.Session, logger);
        }

        public ServerAdmin Admin { get; }
        public AdminChannel Channel { get; }
        public ServerConsole Console { get; }

        // The UDP port it listens on. The config's, or a free one when that was 0.
        public int Port => _listener?.Port ?? 0;

        // Run with the window's keys or stdin as its console, and stopped by Ctrl+C and the system's signals too.
        public bool RunInWindow()
        {
            Console.Listen();
            using var signals = new ShutdownSignals(this);
            var isStopped = Run();
            Console.StopKeys();
            return isStopped;
        }

        // True when it stopped as asked, false when a frame broke or the save on stop failed. Throws
        // ServerConfigException when the port can't be had.
        public bool Run()
        {
            try
            {
                _loop.MainThread.Install();
                if (_setup.folder != null)
                {
                    Channel.Open(_setup.id, _setup.folder);
                }

                Listen();
                _logger.Log(LogLevel.Info, "Type help for the commands.");

                var isStopped = _loop.Run();
                var result = isStopped ? SaveForShutdown() : CrashResult();
                if (isStopped)
                {
                    // A command that ended during the save (an earlier save's write) has its answer on the
                    // queue, and no frame comes to run it.
                    _loop.MainThread.Pump();
                }

                Channel.Close(result);
                return result.ok;
            }
            finally
            {
                // Only answers if nothing above did: a failure before the loop ran.
                Channel.Close(AdminResult.Refused("The server stopped before it could save."));
                StopListening();
                _ended.Set();
            }
        }

        public void Dispose()
        {
            Channel.Dispose();
            _ended.Dispose();
        }

        public void Stop()
        {
            _loop.Stop();
        }

        // Stops and waits for the save, but no longer than a closing console has.
        public void StopAndWait()
        {
            Stop();
            _ended.Wait(MaxShutdownWaitMs);
        }

        // Lets players join. Run does it; a test that runs frames by hand calls it. Local only listens on loopback (see
        // LiteNetListener).
        public void Listen(bool localOnly = false)
        {
            var config = _setup.config;
            var listener = new LiteNetListener(_setup.id);
            if (!listener.Start(config.port, localOnly))
            {
                listener.Stop();
                throw new ServerConfigException($"UDP port {config.port} is in use. Close what uses it or set another port in {ServerConfigFile.FileName}.");
            }

            _listener = listener;
            _game.Session.Listen(listener, new NetHostSettings
            {
                maxPlayers = config.maxPlayers,
                maxWorldUploads = config.maxWorldUploads,
                password = config.password,
                hostName = config.name,
                hasHostPlayer = false,
                adminPassword = config.adminPassword,
                admin = Admin,
                bans = _setup.bans,
            });

            _logger.Log(LogLevel.Info, $"Listening on UDP port {Port}. Players join with this machine's address and the port.");
            if (string.IsNullOrEmpty(config.password))
            {
                _logger.Log(LogLevel.Info, "No password: anyone with the address can join.");
            }

            _emptyPause.Start();
            config.wasServerUp = true;
        }

        // Before the process ends: LiteNetLib's threads would keep it alive.
        public void StopListening()
        {
            _game.Session.Stop();
            _listener = null;
        }

        // Refused when the save failed: the run then ends as failed.
        private AdminResult SaveForShutdown()
        {
            _logger.Log(LogLevel.Info, "Stopping: saving the world.");
            try
            {
                if (_game.Save(null))
                {
                    return AdminResult.Done("Saved and stopped.");
                }
            }
            catch (Exception e)
            {
                _logger.Log(LogLevel.Error, $"The save on stop failed. The last autosave is still there. {e}");
                return AdminResult.Refused($"Stopped, but the save failed: {e.Message}");
            }

            _logger.Log(LogLevel.Error, "The save on stop failed. The last autosave is still there.");
            return AdminResult.Refused("Stopped, but the save failed.");
        }

        private AdminResult CrashResult()
        {
            return AdminResult.Refused(_loop.IsCrashSaved
                ? $"The server crashed. The world was saved to the '{ServerLoop.CrashSlot}' slot."
                : "The server crashed, and the world could not be saved. See the log.");
        }
    }
}
