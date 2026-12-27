using Artmann.Net.LiteNet;

namespace Artmann.Net.Server
{
    // One run of a server: listen for the game's open world, run frames until stopped, then save
    // and close. Stop is safe from any thread (a signal handler).
    public class DedicatedServer : IDisposable
    {
        // Windows ends a closing console a few seconds after asking, saved or not.
        private const int MaxShutdownWaitMs = 4500;

        // The listener closes its socket within about a second of its stop; longer, and the server goes on without it.
        private const int MaxListenerStopMs = 3000;

        // The last work can queue more, but not without end.
        private const int MaxLastPumps = 10;

        private readonly IServerGame _game;
        private readonly ServerSetup _setup;
        private readonly ServerLoop _loop;
        private readonly EmptyServerPause _emptyPause;
        private readonly ILogger _logger;
        private readonly ManualResetEventSlim _ended = new();

        // Null when the game gave the loop.
        private readonly MainThread? _ownMainThread;
        private LiteNetListener? _listener;

        public DedicatedServer(IServerGame game, ServerSetup setup, ILogger logger)
            : this(game, setup, new ServerLoop(game, new MainThread(), new ServerClock(), logger), logger)
        {
            _ownMainThread = _loop.MainThread;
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
            try
            {
                return Run();
            }
            finally
            {
                Console.StopKeys();
            }
        }

        // True when it stopped as asked, false when a frame broke or the save on stop failed. Throws
        // ServerConfigException when the port can't be had.
        public bool Run()
        {
            // A game that installed it itself goes on with it.
            var isInstalledHere = SynchronizationContext.Current != _loop.MainThread;
            var result = AdminResult.Refused("The server stopped before it could save.");
            try
            {
                _loop.MainThread.Install();
                if (_setup.folder != null)
                {
                    Channel.Open(_setup.id, _setup.folder);
                }

                WarnOfOpenKey();
                Listen();
                _logger.Log(LogLevel.Info, "Type help for the commands.");

                var isStopped = _loop.Run();
                result = isStopped ? SaveForShutdown() : CrashResult();
                if (isStopped)
                {
                    // A command that ended during the save (an earlier save's write) has its answer on the
                    // queue, and no frame comes to run it.
                    RunLastWork();
                }

                return result.ok;
            }
            finally
            {
                try
                {
                    // Before the answer to 'stop': whoever sent it can start the next server on the port.
                    StopListening();
                }
                finally
                {
                    Channel.Close(result);
                    if (isInstalledHere)
                    {
                        // Nobody runs its queue from here on: an await after this would never go on.
                        _loop.MainThread.Uninstall();
                    }

                    _ended.Set();
                }
            }
        }

        public void Dispose()
        {
            Channel.Dispose();
            _ownMainThread?.Dispose();

            // Not disposed: a signal's handler can still come to StopAndWait. It holds nothing that needs it.
            _ended.Set();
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
            var listener = new LiteNetListener(_setup.id, extraMessageBytes: SecureTransport.Overhead);
            if (!listener.Start(config.port, localOnly))
            {
                listener.Stop();
                throw new ServerConfigException($"UDP port {config.port} is in use. Close what uses it or set another port in {ServerConfigFile.FileName}.");
            }

            _listener = listener;
            _game.Session.Listen(new SecureListener(listener, _setup.key, _logger), new NetHostSettings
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
            _logger.Log(LogLevel.Info, $"The server's key is {_setup.key.Fingerprint}. Players' games remember it, and won't join a server with another one.");
            if (string.IsNullOrEmpty(config.password))
            {
                _logger.Log(LogLevel.Info, "No password: anyone with the address can join.");
            }

            _emptyPause.Start();
            config.wasServerUp = true;
        }

        // Before the process ends: LiteNetLib's threads would keep it alive. An error of the game's, which hears of each
        // player who leaves, is only logged.
        public void StopListening()
        {
            try
            {
                StopSession();
            }
            finally
            {
                // The session stops it too, unless an error cut that short. Its socket stays a moment for the players to
                // hear of the close: the port must be free before 'stop' is answered.
                _listener?.Stop();
                _listener?.WaitUntilStopped(MaxListenerStopMs);
                _listener = null;
            }
        }

        // A stop that failed goes on with the players left, so each is told. It fails once a player at most.
        private void StopSession()
        {
            for (var tries = _game.Session.ClientCount + 1; tries > 0; tries--)
            {
                try
                {
                    _game.Session.Stop();
                    return;
                }
                catch (Exception e)
                {
                    _logger.Log(LogLevel.Error, $"The game failed as the players were sent away: {e}");
                }
            }
        }

        // Whoever has the key can pass for this server.
        private void WarnOfOpenKey()
        {
            if (_setup.folder != null && ServerKeyFile.IsOpenToOthers(_setup.folder))
            {
                var path = Path.Combine(_setup.folder, ServerKeyFile.FileName);
                _logger.Log(LogLevel.Warn, $"Other users of this machine can read {ServerKeyFile.FileName}, the server's secret key. Run: chmod 600 \"{path}\"");
            }
        }

        // The world is saved by now: an error here is only logged, and the rest still runs.
        private void RunLastWork()
        {
            for (var i = 0; i < MaxLastPumps; i++)
            {
                try
                {
                    _loop.MainThread.Pump();
                }
                catch (Exception e)
                {
                    _logger.Log(LogLevel.Error, $"Work that ended after the save on stop failed: {e}");
                }
            }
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
