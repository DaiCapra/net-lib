using System.IO.Pipes;
using System.Text;
using System.Text.Json;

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
