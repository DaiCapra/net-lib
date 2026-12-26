namespace Artmann.Net.Server.Tests
{
    public class ServerLogTests
    {
        private string _folder;

        [SetUp]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "net-server-log-tests", Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void RemoveFolder()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        [Test]
        public void Lines_Go_To_The_File()
        {
            using (var log = new ServerLog(_folder, 3, 1024))
            {
                log.Log(LogLevel.Info, "hello");
                log.Log(LogLevel.Error, "broken");
            }

            var text = File.ReadAllText(Path.Combine(_folder, "server.log"));
            Assert.That(text, Does.Contain("INFO  hello").And.Contain("ERROR broken"));
        }

        [Test]
        public void Lines_Below_The_Level_Are_Left_Out()
        {
            using (var log = new ServerLog(_folder, new LogConfig { level = ServerLogLevel.Warning }))
            {
                log.Log(LogLevel.Info, "hello");
                log.Log(LogLevel.Warn, "careful");
            }

            var text = File.ReadAllText(Path.Combine(_folder, "server.log"));
            Assert.That(text, Does.Contain("WARN  careful").And.Not.Contain("hello"));
        }

        [Test]
        public void Full_Files_Rotate_And_The_Oldest_Goes()
        {
            using (var log = new ServerLog(_folder, 3, 100))
            {
                for (var i = 0; i < 50; i++)
                {
                    log.Log(LogLevel.Info, $"line {i} with some padding to fill the file");
                }
            }

            var files = Directory.GetFiles(_folder).Select(Path.GetFileName).OrderBy(name => name).ToList();
            Assert.That(files, Is.EqualTo(new[] { "server.1.log", "server.2.log", "server.log" }));
            Assert.That(File.ReadAllText(Path.Combine(_folder, "server.log")), Does.Contain("line 49"));
        }

        [Test]
        public void Survives_A_Folder_It_Cannot_Write()
        {
            Directory.CreateDirectory(_folder);
            var blocked = Path.Combine(_folder, "blocked");
            File.WriteAllText(blocked, "a file where the folder should be");

            var log = new ServerLog(blocked, 2, 1000);
            log.Log(LogLevel.Info, "one");
            log.Log(LogLevel.Info, "two");

            Assert.That(() => log.Dispose(), Throws.Nothing);
        }
    }
}
