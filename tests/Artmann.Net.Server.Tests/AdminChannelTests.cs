using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artmann.Net.Server.Tests
{
    // The CLI talking to a running server over the local channel.
    public class AdminChannelTests : ServerTestBase
    {
        private const int WaitMs = 300;

        [Test]
        public void Status_Round_Trips()
        {
            server.Channel.Open(Id, folder);

            var exitCode = SendWhileRunning(new AdminRequest { command = "status" }, out var result);

            Assert.That(exitCode, Is.EqualTo(AdminClient.Done));
            Assert.That(result.message, Does.Contain(setup.config.name));
        }

        // What --json prints.
        [Test]
        public void Data_Comes_Through_As_Json()
        {
            server.Channel.Open(Id, folder);
            SendWhileRunning(new AdminRequest { command = "status" }, out var result);

            var json = JsonDocument.Parse(JsonFiles.ToText(result)).RootElement;

            Assert.That(json.EnumerateObject().Select(field => field.Name), Is.EqualTo(new[] { "ok", "message", "data" }));
            Assert.That(json.GetProperty("data").GetProperty("maxPlayers").GetInt32(), Is.EqualTo(4));
        }

        // The answer comes from a frame, on the main thread.
        [Test]
        public void Request_Waits_For_A_Frame()
        {
            server.Channel.Open(Id, folder);

            var send = Send(new AdminRequest { command = "status" });
            Thread.Sleep(WaitMs);
            Assert.That(send.IsCompleted, Is.False);

            Frames(() => send.IsCompleted);
            Assert.That(send.Result.exitCode, Is.EqualTo(AdminClient.Done));
        }

        [Test]
        public void Refused_Command_Exits_With_One()
        {
            server.Channel.Open(Id, folder);

            var exitCode = SendWhileRunning(new AdminRequest { command = "kick", argument = "nobody" }, out var result);

            Assert.That(exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(result.message, Does.Contain("nobody"));
        }

        [Test]
        public void No_Server_Exits_With_Two()
        {
            var exitCode = AdminClient.Send(Id, folder, new AdminRequest { command = "status" }, out var result);

            Assert.That(exitCode, Is.EqualTo(AdminClient.NotRunning));
            Assert.That(AdminClient.IsRunning(Id, folder), Is.False);
            Assert.That(result.message, Does.Contain(folder));
        }

        [Test]
        public void Bad_Request_Leaves_The_Server_Serving()
        {
            server.Channel.Open(Id, folder);

            using (var pipe = new NamedPipeClientStream(".", AdminAddress.For(Id, folder), PipeDirection.InOut))
            {
                pipe.Connect(2000);
                pipe.Write(Encoding.UTF8.GetBytes("{ not json\n"));
                using var reader = new StreamReader(pipe);
                var read = Task.Run(reader.ReadLine);
                Frames(() => read.IsCompleted);
                Assert.That(read.Result, Does.Contain("not understood"));
            }

            Assert.That(SendWhileRunning(new AdminRequest { command = "status" }, out _), Is.EqualTo(AdminClient.Done));
        }

        [Test]
        public void Too_Long_A_Request_Is_Refused()
        {
            server.Channel.Open(Id, folder);

            var exitCode = SendWhileRunning(new AdminRequest { command = "kick", argument = new string('a', 100000) }, out var result);

            Assert.That(exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(result.message, Does.Contain("not understood"));
        }

        [Test]
        public void Client_That_Sends_Nothing_Holds_Up_Nobody()
        {
            server.Channel.Open(Id, folder);
            using var silent = new NamedPipeClientStream(".", AdminAddress.For(Id, folder), PipeDirection.InOut);
            silent.Connect(2000);

            Assert.That(SendWhileRunning(new AdminRequest { command = "status" }, out _), Is.EqualTo(AdminClient.Done));

            var closing = Stopwatch.StartNew();
            server.Channel.Close(AdminResult.Done("Stopped."));
            Assert.That(closing.ElapsedMilliseconds, Is.LessThan(900), "the stop waited for the silent client");
        }

        [Test]
        public void Data_That_Is_No_Json_Is_Told()
        {
            var endless = new List<object>();
            endless.Add(endless);
            server.Dispose();
            game = new DataServer { data = endless };
            server = new DedicatedServer(game, setup, loop, logger);
            server.Channel.Open(Id, folder);

            SendWhileRunning(new AdminRequest { command = "mode", argument = "Up" }, out var result);

            Assert.That(result.ok, Is.False);
            Assert.That(result.message, Does.Contain("its answer could not be sent"));
            Assert.That(logger.lines, Has.Some.StartsWith("Error"));
        }

        // It may be a list the next frame changes.
        [Test]
        public void Data_Is_Read_On_The_Main_Thread()
        {
            var data = new ThreadData();
            server.Dispose();
            game = new DataServer { data = data };
            server = new DedicatedServer(game, setup, loop, logger);
            server.Channel.Open(Id, folder);

            SendWhileRunning(new AdminRequest { command = "mode", argument = "Up" }, out var result);

            Assert.That(result.ok, Is.True, result.message);
            Assert.That(data.readOn, Is.EqualTo(new[] { Environment.CurrentManagedThreadId }));
        }

        // As when the server is killed.
        [Test]
        public void Connection_That_Ends_Without_An_Answer_Is_Told()
        {
            using var pipe = new NamedPipeServerStream(AdminAddress.For(Id, folder), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var send = Send(new AdminRequest { command = "status" });
            pipe.WaitForConnection();
            pipe.Dispose();

            Assert.That(send.Wait(5000), Is.True);
            Assert.That(send.Result.exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(send.Result.answer.message, Does.StartWith("The server did not answer"));
        }

        [Test]
        public void Second_Server_On_The_Folder_Leaves_The_First_Reachable()
        {
            server.Channel.Open(Id, folder);
            var second = new AdminChannel(server.Admin, loop.MainThread, logger);

            Assert.That(() => second.Open(Id, folder), Throws.InstanceOf<ServerConfigException>());
            second.Close(AdminResult.Refused("Stopped."));
            second.Dispose();

            Assert.That(SendWhileRunning(new AdminRequest { command = "status" }, out _), Is.EqualTo(AdminClient.Done));
        }

        [Test]
        [Platform(Exclude = "Win")]
        public void Socket_Of_A_Killed_Server_Is_Replaced()
        {
            File.WriteAllText(AdminAddress.For(Id, folder), "");

            server.Channel.Open(Id, folder);

            Assert.That(SendWhileRunning(new AdminRequest { command = "status" }, out _), Is.EqualTo(AdminClient.Done));
        }

        // A save answers once it is written.
        [Test]
        public void Command_That_Goes_On_Answers_At_Its_End()
        {
            server.Channel.Open(Id, folder);
            var send = Send(new AdminRequest { command = "save" });
            Frames(() => game.log.Contains("save"));
            Thread.Sleep(WaitMs);
            Assert.That(send.IsCompleted, Is.False);

            game.write.SetResult(true);
            Frames(() => send.IsCompleted);

            Assert.That(send.Result.answer.message, Is.EqualTo("Saved."));
        }

        [Test]
        public void Thrown_Command_Is_Refused_And_The_Server_Runs_On()
        {
            game.onExecute = () => throw new InvalidOperationException("boom");
            AdminResult mode = null;
            AdminResult status = null;
            Task cli = null;
            game.onFrame = () => cli ??= Task.Run(() =>
            {
                AdminClient.Send(Id, folder, new AdminRequest { command = "mode", argument = "Up" }, out mode);
                AdminClient.Send(Id, folder, new AdminRequest { command = "status" }, out status);
                server.Stop();
            });

            Assert.That(server.Run(), Is.True, "the server crashed");

            Assert.That(cli.Wait(10000), Is.True);
            Assert.That(mode.ok, Is.False);
            Assert.That(mode.message, Is.EqualTo("'mode' failed: boom"));
            Assert.That(status.ok, Is.True);
            Assert.That(logger.lines.Where(line => line.StartsWith("Error")).ToList(), Has.Count.EqualTo(1).And.Some.Contains("boom"));
        }

        [Test]
        public void Command_That_Throws_At_Its_End_Is_Refused_At_Once()
        {
            server.Channel.Open(Id, folder);
            var send = Send(new AdminRequest { command = "save" });
            Frames(() => game.log.Contains("save"));

            game.write.SetException(new IOException("disk full"));
            Frames(() => send.IsCompleted);

            Assert.That(send.Result.exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(send.Result.answer.message, Is.EqualTo("'save' failed: disk full"));
            Assert.That(logger.lines.Where(line => line.StartsWith("Error")).ToList(), Has.Count.EqualTo(1).And.Some.Contains("disk full"));
        }

        // A request still waiting for a frame when the server goes down gets its answer at
        // once, instead of the CLI waiting out its timeout on a main thread nobody pumps.
        [Test]
        public void Request_Waiting_When_The_Server_Stops_Is_Answered_At_Once()
        {
            server.Channel.Open(Id, folder);
            var send = Send(new AdminRequest { command = "status" });
            Thread.Sleep(WaitMs);
            Assert.That(send.IsCompleted, Is.False, "setup: the request waits for a frame");

            server.Channel.Close(AdminResult.Refused("Stopped."));

            Assert.That(send.Wait(5000), Is.True, "the CLI was left waiting");
            Assert.That(send.Result.exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(send.Result.answer.message, Does.Contain("stopped before it could answer"));
        }

        [Test]
        public void Stop_Waiting_When_The_Server_Stops_Is_Answered_With_How_It_Ended()
        {
            server.Channel.Open(Id, folder);
            var send = Send(new AdminRequest { command = "stop" });
            Thread.Sleep(WaitMs);
            Assert.That(send.IsCompleted, Is.False, "setup: the request waits for a frame");

            server.Channel.Close(AdminResult.Done("Saved and stopped."));

            Assert.That(send.Wait(5000), Is.True, "the CLI was left waiting");
            Assert.That(send.Result.exitCode, Is.EqualTo(AdminClient.Done));
            Assert.That(send.Result.answer.message, Is.EqualTo("Saved and stopped."));
        }

        // The one instance the name can have is taken, and busy: this server can't make its pipe until that one is gone.
        [Test]
        [Platform("Win")]
        public void Pipe_That_Cannot_Be_Made_Is_Told_Once_And_Tried_Again()
        {
            var name = AdminAddress.For(Id, folder);
            using var taken = new NamedPipeServerStream(name, PipeDirection.InOut, 1);
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            client.Connect(2000);

            OpenWhileBlocked(folder, () =>
            {
                client.Dispose();
                taken.Dispose();
            });
        }

        // No folder to put the socket in, as one that can't hold a socket.
        [Test]
        [Platform(Exclude = "Win")]
        public void Socket_That_Cannot_Be_Made_Is_Told_Once_And_Tried_Again()
        {
            var missing = Path.Combine(folder, "missing");

            OpenWhileBlocked(missing, () => Directory.CreateDirectory(missing));
        }

        // As the socket of another user's server.
        [Test]
        [Platform(Exclude = "Win")]
        public void Server_That_Turns_This_User_Away_Is_Running()
        {
            if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            {
                Assert.Ignore("Nothing turns root away.");
                return;
            }

            server.Channel.Open(Id, folder);
            var socket = AdminAddress.For(Id, folder);
            Assert.That(() => File.Exists(socket), Is.True.After(5000, 20));
            File.SetUnixFileMode(socket, UnixFileMode.None);

            Assert.That(AdminClient.IsRunning(Id, folder), Is.True);
            Assert.That(AdminClient.Send(Id, folder, new AdminRequest { command = "status" }, out var result), Is.EqualTo(AdminClient.Refused));
            Assert.That(result.message, Does.Contain("another user"));
        }

        // Its end may need a frame that never comes.
        [Test]
        public void Command_Still_Going_When_The_Server_Stops_Is_Answered_At_Once()
        {
            Task<(int exitCode, AdminResult answer)> save = null;
            game.onFrame = () =>
            {
                save ??= Send(new AdminRequest { command = "save" });
                if (game.log.Contains("save"))
                {
                    server.Stop();
                }
            };

            Assert.That(server.Run(), Is.True);

            Assert.That(save.Wait(5000), Is.True, "the CLI was left waiting");
            Assert.That(save.Result.exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(save.Result.answer.message, Is.EqualTo("The server stopped before the command finished."));
        }

        // The stop waits for the write, so the save did end: its answer is on the main thread's queue, and no
        // frame comes to run it.
        [Test]
        public void Save_That_Ended_While_The_Server_Stopped_Keeps_Its_Answer()
        {
            Task<(int exitCode, AdminResult answer)> save = null;
            game.onFrame = () =>
            {
                save ??= Send(new AdminRequest { command = "save" });
                if (game.log.Contains("save"))
                {
                    server.Stop();
                }
            };

            // The write ends on a thread of its own, as a real one does.
            game.onSave = () => Task.Run(() => game.write.SetResult(true)).Wait();

            Assert.That(server.Run(), Is.True);

            Assert.That(save.Wait(5000), Is.True, "the CLI was left waiting");
            Assert.That(save.Result.answer.message, Is.EqualTo("Saved."));
        }

        // The world is saved by then: a command would change nothing that is kept.
        [Test]
        public void Command_Sent_While_The_Server_Stops_Is_Refused()
        {
            Task<(int exitCode, AdminResult answer)> mode = null;
            game.onFrame = () => server.Stop();
            game.onSave = () =>
            {
                mode = Send(new AdminRequest { command = "mode", argument = "Down" });
                Thread.Sleep(300);
            };

            Assert.That(server.Run(), Is.True);

            Assert.That(mode.Wait(5000), Is.True, "the CLI was left waiting");
            Assert.That(mode.Result.exitCode, Is.EqualTo(AdminClient.Refused));
            Assert.That(game.log, Has.None.EqualTo("mode Down"));
        }

        [Test]
        public void Command_That_Ended_Before_The_Server_Stops_Keeps_Its_Answer()
        {
            server.Channel.Open(Id, folder);
            var send = Send(new AdminRequest { command = "save" });
            Frames(() => game.log.Contains("save"));

            game.write.SetResult(true);
            server.Channel.Close(AdminResult.Done("Stopped."));

            Assert.That(send.Wait(5000), Is.True, "the CLI was left waiting");
            Assert.That(send.Result.answer.message, Is.EqualTo("Saved."));
        }

        // Its commands answer with data.
        private class DataServer : CounterServer, IServerGame
        {
            public object data;

            AdminResult IServerGame.Execute(string command, string argument)
            {
                return AdminResult.Done($"Did {command}.", data);
            }
        }

        // Notes which threads read it.
        private class ThreadData
        {
            [JsonIgnore] public readonly List<int> readOn = new();

            public int value
            {
                get
                {
                    readOn.Add(Environment.CurrentManagedThreadId);
                    return 1;
                }
            }
        }

        private class LockedLogger : ILogger
        {
            private readonly List<string> _lines = new();

            public List<string> Lines
            {
                get
                {
                    lock (_lines)
                    {
                        return _lines.ToList();
                    }
                }
            }

            public void Log(LogLevel level, string message)
            {
                lock (_lines)
                {
                    _lines.Add($"{level} {message}");
                }
            }
        }

        // Opens a channel that can't listen until unblock is called.
        private void OpenWhileBlocked(string dataFolder, Action unblock)
        {
            var log = new LockedLogger();
            using var channel = new AdminChannel(server.Admin, loop.MainThread, log);
            channel.Open(Id, dataFolder);

            // Long enough for several tries.
            Thread.Sleep(2500);
            Assert.That(log.Lines, Has.Count.EqualTo(2));
            Assert.That(log.Lines[0], Does.StartWith("Warn The admin channel could not accept: "));
            Assert.That(log.Lines[1], Does.StartWith("Warn Commands from the command line can't reach this server"));

            unblock();
            Assert.That(() => log.Lines.Count, Is.EqualTo(3).After(20000, 50));
            Assert.That(log.Lines[2], Is.EqualTo("Info Commands from the command line can reach this server again."));

            var send = Task.Run(() => AdminClient.Send(Id, dataFolder, new AdminRequest { command = "status" }, out _));
            Frames(() => send.IsCompleted);
            Assert.That(send.Result, Is.EqualTo(AdminClient.Done));
            channel.Close(AdminResult.Refused("The test ended."));
        }

        private Task<(int exitCode, AdminResult answer)> Send(AdminRequest request)
        {
            return Task.Run(() =>
            {
                var exitCode = AdminClient.Send(Id, folder, request, out var answer);
                return (exitCode, answer);
            });
        }

        // Sends from another thread while this one runs frames, as the server would.
        private int SendWhileRunning(AdminRequest request, out AdminResult result)
        {
            var send = Send(request);
            Frames(() => send.IsCompleted);
            result = send.Result.answer;
            return send.Result.exitCode;
        }
    }
}
