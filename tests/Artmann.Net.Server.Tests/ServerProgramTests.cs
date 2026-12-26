using System.CommandLine;

namespace Artmann.Net.Server.Tests
{
    public class ServerProgramTests
    {
        private const int Stopped = 0;
        private const int Failed = 1;

        private string _folder;
        private ServerProgram<ServerConfig> _program;
        private ServerSetup _setup;

        [SetUp]
        public void MakeProgram()
        {
            _folder = Path.Combine(Path.GetTempPath(), "net-server-program-tests", Guid.NewGuid().ToString("N"));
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

        [TearDown]
        public void RemoveFolder()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        [TestCase]
        [TestCase("run")]
        public void Runs_On_What_The_Folder_Holds(params string[] command)
        {
            Assert.That(Invoke(command), Is.EqualTo(Stopped));

            Assert.That(_setup.id, Is.EqualTo("counter"));
            Assert.That(_setup.folder, Is.EqualTo(_folder));
            Assert.That(_setup.commands, Is.SameAs(CounterServer.Commands));
            Assert.That(File.Exists(Path.Combine(_folder, ServerConfigFile.FileName)), Is.True);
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
        public void Config_Check_Does_Not_Start()
        {
            Assert.That(Invoke("config", "check"), Is.EqualTo(Stopped), "no file yet");
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, ServerConfigFile.FileName), "{\"port\": 0}");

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

        private int Invoke(params string[] command)
        {
            return _program.CommandLine().Parse(command.Append("--data").Append(_folder).ToArray()).Invoke();
        }
    }
}
