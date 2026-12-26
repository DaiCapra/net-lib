using System.CommandLine;

namespace Artmann.Net.Server.Tests
{
    public class ServerProgramTests : FolderTestBase
    {
        private const int Stopped = 0;
        private const int Failed = 1;

        private ServerProgram<ServerConfig> _program;
        private ServerSetup _setup;

        [SetUp]
        public void MakeProgram()
        {
            _setup = null;
            _program = new ServerProgram<ServerConfig>
            {
                id = "counter",
                title = "Counter",
                commands = CounterServer.Commands,
                run = (setup, _) =>
                {
                    _setup = setup;
                    return true;
                },
            };
        }

        // The server makes it.
        private string DataFolder => Path.Combine(folder, "data");

        [TestCase]
        [TestCase("run")]
        public void Runs_On_What_The_Folder_Holds(params string[] command)
        {
            Assert.That(Invoke(command), Is.EqualTo(Stopped));

            Assert.That(_setup.id, Is.EqualTo("counter"));
            Assert.That(_setup.folder, Is.EqualTo(DataFolder));
            Assert.That(_setup.commands, Is.SameAs(CounterServer.Commands));
            Assert.That(File.Exists(Path.Combine(DataFolder, ServerConfigFile.FileName)), Is.True);
        }

        [Test]
        public void Crash_Or_Error_Exits_With_One()
        {
            _program.run = (_, _) => false;
            Assert.That(Invoke("run"), Is.EqualTo(Failed));

            _program.run = (_, _) => throw new ServerConfigException("No.");
            Assert.That(Invoke("run"), Is.EqualTo(Failed));
        }

        [Test]
        public void Error_Before_The_Server_Is_Up_Is_Told_As_A_Failed_Start()
        {
            _program.run = (_, _) => throw new InvalidOperationException("boom");

            Assert.That(ErrorOf("run"), Does.StartWith("Could not start: ").And.Contain("boom"));
        }

        [Test]
        public void Error_After_The_Server_Was_Up_Is_Not_Told_As_A_Failed_Start()
        {
            _program.run = (setup, config) =>
            {
                config.port = 0;
                RunServer(setup);
                throw new InvalidOperationException("boom");
            };

            Assert.That(ErrorOf("run"), Does.StartWith("The server stopped on an error: ").And.Contain("boom"));
        }

        [Test]
        public void Config_Check_Does_Not_Start()
        {
            Assert.That(Invoke("config", "check"), Is.EqualTo(Stopped), "no file yet");
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(Path.Combine(DataFolder, ServerConfigFile.FileName), "{\"port\": 0}");

            Assert.That(Invoke("config", "check"), Is.EqualTo(Failed));
            Assert.That(_setup, Is.Null);
        }

        [TestCase("status")]
        [TestCase("kick", "Sam")]
        [TestCase("mode", "Up")]
        public void Admin_Command_Without_A_Server_Exits_With_Two(params string[] command)
        {
            Assert.That(Invoke(command), Is.EqualTo(AdminClient.NotRunning));
        }

        // One frame of a server.
        private static void RunServer(ServerSetup setup)
        {
            var game = new CounterServer();
            using var mainThread = new MainThread();
            using var server = new DedicatedServer(game, setup, new ServerLoop(game, mainThread, new SteppedClock(), new ListLogger()), new ListLogger());
            game.onFrame = server.Stop;
            server.Run();
        }

        // What a run that failed printed as its error.
        private string ErrorOf(params string[] command)
        {
            var before = Console.Error;
            var error = new StringWriter();
            Console.SetError(error);
            try
            {
                Assert.That(Invoke(command), Is.EqualTo(Failed));
            }
            finally
            {
                Console.SetError(before);
            }

            return error.ToString();
        }

        private int Invoke(params string[] command)
        {
            return _program.CommandLine().Parse(command.Append("--data").Append(DataFolder).ToArray()).Invoke();
        }
    }
}
