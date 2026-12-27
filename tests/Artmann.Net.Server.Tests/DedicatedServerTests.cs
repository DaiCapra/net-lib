using System.Net;
using System.Net.Sockets;

namespace Artmann.Net.Server.Tests
{
    public class DedicatedServerTests : ServerTestBase
    {
        // The whole run: frames, a command from the CLI, and a stop that saves.
        [Test]
        public void Runs_Frames_Takes_A_Command_And_Saves_On_Stop()
        {
            var answers = new List<string>();
            Task cli = null;
            game.onFrame = () => cli ??= Task.Run(() =>
            {
                AdminClient.Send(Id, folder, new AdminRequest { command = "mode", argument = "Down" }, out var mode);
                answers.Add(mode.message);
                AdminClient.Send(Id, folder, new AdminRequest { command = "stop" }, out var stop);
                answers.Add(stop.message);
            });

            Assert.That(server.Run(), Is.True);

            Assert.That(cli.Wait(10000), Is.True);
            Assert.That(answers, Is.EqualTo(new[] { "Did mode.", "Saved and stopped." }));
            Assert.That(game.FrameCount, Is.GreaterThan(1));
            Assert.That(game.log, Is.EqualTo(new[] { "pause", "mode Down", "save on stop" }));
            Assert.That(server.Port, Is.Zero);
        }

        // A second game needs no more than this.
        [Test]
        public void Makes_Its_Own_Loop_When_The_Game_Gives_None()
        {
            using var own = new DedicatedServer(game, setup, logger);
            game.onFrame = own.Stop;
            var before = SynchronizationContext.Current;

            Assert.That(own.Run(), Is.True);

            Assert.That(SynchronizationContext.Current, Is.SameAs(before));
            Assert.That(game.FrameCount, Is.EqualTo(1));
        }

        [Test]
        public void Broken_Frame_Saves_Only_The_Crash_Slot()
        {
            game.onFrame = () => throw new InvalidOperationException("boom");

            Assert.That(server.Run(), Is.False);

            Assert.That(game.log, Is.EqualTo(new[] { "pause", $"save {ServerLoop.CrashSlot}" }));
            Assert.That(loop.IsCrashSaved, Is.True);
            Assert.That(logger.lines, Has.Some.StartsWith("Error").And.Some.Contains("boom"));
        }

        // The run ends as failed, and the log and whoever sent the 'stop' are told.
        [Test]
        public void Failed_Save_On_Stop_Is_Told()
        {
            game.canSave = false;
            AdminResult stop = null;
            Task cli = null;
            game.onFrame = () => cli ??= Task.Run(() => AdminClient.Send(Id, folder, new AdminRequest { command = "stop" }, out stop));

            Assert.That(server.Run(), Is.False);

            Assert.That(cli.Wait(10000), Is.True);
            Assert.That(stop.ok, Is.False);
            Assert.That(stop.message, Is.EqualTo("Stopped, but the save failed."));
            Assert.That(logger.lines, Has.Some.StartsWith("Error The save on stop failed."));
        }

        // The same as a save that failed, with the reason.
        [Test]
        public void Thrown_Save_On_Stop_Is_Told()
        {
            game.onSave = () => throw new IOException("disk full");
            AdminResult stop = null;
            Task cli = null;
            game.onFrame = () => cli ??= Task.Run(() => AdminClient.Send(Id, folder, new AdminRequest { command = "stop" }, out stop));

            Assert.That(server.Run(), Is.False);

            Assert.That(cli.Wait(10000), Is.True);
            Assert.That(stop.ok, Is.False);
            Assert.That(stop.message, Is.EqualTo("Stopped, but the save failed: disk full"));
            Assert.That(logger.lines, Has.Some.StartsWith("Error The save on stop failed.").And.Some.Contains("disk full"));
            Assert.That(game.log, Has.None.Contains(ServerLoop.CrashSlot));
            Assert.That(server.Port, Is.Zero);
        }

        [Test]
        public void Port_In_Use_Stops_The_Start()
        {
            using var taken = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            setup.config.port = ((IPEndPoint)taken.Client.LocalEndPoint).Port;

            Assert.That(() => server.Run(), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(setup.config.port.ToString()));
        }

        [Test]
        public void Empty_Server_Is_Paused_And_A_Player_Starts_It()
        {
            server.Listen();
            var client = Join();
            Assert.That(game.isPaused, Is.False);

            client.Disconnect();
            Frames(() => game.Session.Players.Count == 0 && game.isPaused);

            Assert.That(game.log, Is.EqualTo(new[] { "pause", "resume", "save and pause" }));
        }

        [Test]
        public void Pause_Can_Be_Turned_Off()
        {
            setup.config.pauseWhenEmpty = false;

            server.Listen();

            Assert.That(game.log, Is.Empty);
        }

        [Test]
        public void Joins_And_Leaves_Are_Logged_With_The_Address()
        {
            server.Listen();
            var client = Join("Sam");

            Assert.That(logger.lines, Has.Some.StartsWith("Info Sam joined from 127.0.0.1"));
            client.Disconnect();
            Frames(() => logger.lines.Contains("Info Sam left (0 on)"));
        }

        [Test]
        public void Time_Before_The_Run_Is_Not_Played()
        {
            var clock = new SteppedClock();
            var ownLoop = new ServerLoop(game, new MainThread(), clock, logger);
            clock.Skip(60);
            game.onFrame = ownLoop.Stop;

            ownLoop.Run();

            Assert.That(clock.UnscaledDeltaTime, Is.LessThan(1f));
        }

        [Test]
        public void Posted_Work_Runs_In_A_Frame()
        {
            var ran = false;
            loop.MainThread.Post(_ => ran = true, null);
            Assert.That(ran, Is.False);

            loop.Frame();

            Assert.That(ran, Is.True);
        }

        // The save is done: what fails after it is logged, and doesn't make the run a failed one.
        [Test]
        public void Work_That_Fails_After_The_Save_Is_Only_Logged()
        {
            var ran = false;
            game.onFrame = loop.Stop;
            game.onSave = () =>
            {
                loop.MainThread.Post(_ => throw new InvalidOperationException("boom"), null);
                loop.MainThread.Post(_ => ran = true, null);
            };

            Assert.That(server.Run(), Is.True);

            Assert.That(ran, Is.True);
            Assert.That(logger.lines, Has.Some.StartsWith("Error").And.Some.Contains("boom"));
        }

        [Test]
        public void Work_That_Fails_During_The_Save_Does_Not_Cut_It_Off()
        {
            var isWritten = false;
            game.onFrame = loop.Stop;
            game.onSave = () => isWritten = WriteWithFailingWork();

            Assert.That(server.Run(), Is.True);

            Assert.That(isWritten, Is.True);
            Assert.That(logger.lines, Has.Some.StartsWith("Error").And.Some.Contains("stray"));
        }

        [Test]
        public void Work_That_Fails_During_The_Crash_Save_Does_Not_Cut_It_Off()
        {
            game.onFrame = () => throw new InvalidOperationException("boom");
            game.onSave = () => WriteWithFailingWork();

            Assert.That(server.Run(), Is.False);

            Assert.That(loop.IsCrashSaved, Is.True);
            Assert.That(logger.lines, Has.Some.Contains("boom").And.Some.Contains("stray"));
        }

        // The world is broken, and a 'save' would put it over a good one.
        [Test]
        public void Commands_Are_Refused_During_The_Crash_Save()
        {
            AdminResult save = null;
            game.onFrame = () => throw new InvalidOperationException("boom");
            game.onSave = () => save = server.Admin.Execute("save", null);

            Assert.That(server.Run(), Is.False);

            Assert.That(save.message, Is.EqualTo("The server is stopping."));
            Assert.That(game.log, Has.None.EqualTo("save"));
        }

        [Test]
        public void Game_That_Fails_As_Players_Leave_Does_Not_Keep_The_Port_Or_The_Result()
        {
            server.Listen();
            var port = server.Port;
            var clients = new[] { Join("Ann"), Join("Bob") };
            var left = 0;
            game.Session.PlayerLeft += (_, _) =>
            {
                left++;
                throw new InvalidOperationException("boom");
            };

            Assert.That(server.StopListening, Throws.Nothing);

            Assert.That(left, Is.EqualTo(clients.Length));
            Assert.That(server.Port, Is.Zero);
            Assert.That(game.Session.IsListening, Is.False);
            Assert.That(logger.lines.Count(line => line.StartsWith("Error") && line.Contains("boom")), Is.EqualTo(clients.Length));
            Assert.That(() => new UdpClient(new IPEndPoint(IPAddress.Loopback, port)).Dispose(), Throws.Nothing.After(2000, 50));
        }

        // A second Ctrl+C as the run ends.
        [Test]
        public void Signal_After_The_End_Does_Nothing()
        {
            var own = new DedicatedServer(game, setup, logger);
            game.onFrame = own.Stop;
            own.Run();
            own.Dispose();

            Assert.That(own.StopAndWait, Throws.Nothing);
        }

        [Test]
        [Platform(Exclude = "Win")]
        public void Key_Others_Can_Read_Is_Warned_Of()
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            setup.key = ServerKeyFile.Load(folder);
            var path = Path.Combine(folder, ServerKeyFile.FileName);
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.OtherRead);
            game.onFrame = loop.Stop;

            server.Run();

            Assert.That(logger.lines, Has.Some.StartsWith("Warn").And.Some.Contains("chmod 600"));
        }

        // A script that restarts the server waits for the answer to 'stop'.
        [Test]
        public void Port_Is_Free_When_Stop_Is_Answered()
        {
            Task cli = null;
            game.onFrame = () =>
            {
                var port = server.Port;
                cli ??= Task.Run(() =>
                {
                    AdminClient.Send(Id, folder, new AdminRequest { command = "stop" }, out _);
                    using var next = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                });
            };

            Assert.That(server.Run(), Is.True);

            Assert.That(() => cli.Wait(10000), Is.True);
        }

        [Test]
        public void Context_The_Game_Installed_Stays()
        {
            loop.MainThread.Install();
            game.onFrame = loop.Stop;

            server.Run();

            Assert.That(SynchronizationContext.Current, Is.SameAs(loop.MainThread));
        }

        // A save as a game does it: it waits for its write, while other work on the queue fails.
        private bool WriteWithFailingWork()
        {
            var write = new TaskCompletionSource<bool>();
            loop.MainThread.Post(_ => throw new InvalidOperationException("stray"), null);
            loop.MainThread.Post(_ => write.SetResult(true), null);
            return loop.MainThread.Wait(write.Task);
        }
    }
}
