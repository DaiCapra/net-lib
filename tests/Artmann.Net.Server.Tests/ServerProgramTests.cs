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

        [Test]
        public void Config_Check_Reads_Every_File_Before_The_First_Run()
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(Path.Combine(DataFolder, BanFile.FileName), "{");

            Assert.That(Invoke("config", "check"), Is.EqualTo(Failed));
        }

        // The second one asks while the first still loads its world, so before that one listens for the CLI.
        [Test]
        public void Second_Server_On_The_Folder_Is_Refused()
        {
            var second = -1;
            var runs = 0;
            _program.run = (_, _) =>
            {
                runs++;
                second = Invoke("run");
                return true;
            };

            Assert.That(Invoke("run"), Is.EqualTo(Stopped));
            Assert.That(second, Is.EqualTo(Failed));
            Assert.That(runs, Is.EqualTo(1));

            _program.run = (_, _) => true;
            Assert.That(Invoke("run"), Is.EqualTo(Stopped), "the folder is still locked");
        }

        [Test]
        public void Server_Started_As_The_Last_One_Ends_Waits_For_It()
        {
            Directory.CreateDirectory(DataFolder);
            var last = DataFolderLock.Take(DataFolder);
            var end = Task.Run(() =>
            {
                Thread.Sleep(300);
                last.Dispose();
            });

            Assert.That(Invoke("run"), Is.EqualTo(Stopped));
            end.Wait();
        }

        // A shell's Tab puts a slash after a folder.
        [Test]
        public void Slash_After_The_Folder_Is_The_Same_Folder()
        {
            var slashed = DataFolder + Path.DirectorySeparatorChar;

            Assert.That(AdminAddress.For("counter", slashed), Is.EqualTo(AdminAddress.For("counter", DataFolder)));
            Assert.That(_program.CommandLine().Parse(new[] { "--data", slashed }).Invoke(), Is.EqualTo(Stopped));
            Assert.That(_setup.folder, Is.EqualTo(DataFolder));
        }

        [Test]
        [Platform(Exclude = "Win")]
        public void Too_Long_A_Folder_Is_Told()
        {
            var folder = Path.Combine(DataFolder, new string('a', 100));

            Assert.That(() => AdminAddress.For("counter", folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains("too long"));
            Assert.That(AdminClient.Send("counter", folder, new AdminRequest { command = "status" }, out var result), Is.EqualTo(AdminClient.Refused));
            Assert.That(result.message, Does.Contain("too long"));
        }

        // Parsed as ServerProgram's comment says.
        [Test]
        public void Argument_That_Starts_With_An_At_Sign_Is_Kept()
        {
            var parsing = new ParserConfiguration { ResponseFileTokenReplacer = null };

            var result = _program.CommandLine().Parse(new[] { "kick", "@Sam", "--data", DataFolder }, parsing);

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.GetValue<string>("player"), Is.EqualTo("@Sam"));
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
