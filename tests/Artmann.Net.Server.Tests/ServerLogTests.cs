using System.Globalization;

namespace Artmann.Net.Server.Tests
{
    public class ServerLogTests : FolderTestBase
    {
        // The log makes it.
        private string LogFolder => Path.Combine(folder, "logs");

        [Test]
        public void Lines_Go_To_The_File()
        {
            using (var log = new ServerLog(LogFolder, 3, 1024))
            {
                log.Log(LogLevel.Info, "hello");
                log.Log(LogLevel.Error, "broken");
            }

            var text = File.ReadAllText(Path.Combine(LogFolder, "server.log"));
            Assert.That(text, Does.Contain("INFO  hello").And.Contain("ERROR broken"));
        }

        [Test]
        public void Lines_Below_The_Level_Are_Left_Out()
        {
            using (var log = new ServerLog(LogFolder, new LogConfig { level = ServerLogLevel.Warning }))
            {
                log.Log(LogLevel.Info, "hello");
                log.Log(LogLevel.Warn, "careful");
            }

            var text = File.ReadAllText(Path.Combine(LogFolder, "server.log"));
            Assert.That(text, Does.Contain("WARN  careful").And.Not.Contain("hello"));
        }

        [Test]
        public void Full_Files_Rotate_And_The_Oldest_Goes()
        {
            using (var log = new ServerLog(LogFolder, 3, 100))
            {
                for (var i = 0; i < 50; i++)
                {
                    log.Log(LogLevel.Info, $"line {i} with some padding to fill the file");
                }
            }

            var files = Directory.GetFiles(LogFolder).Select(Path.GetFileName).OrderBy(name => name).ToList();
            Assert.That(files, Is.EqualTo(new[] { "server.1.log", "server.2.log", "server.log" }));
            Assert.That(File.ReadAllText(Path.Combine(LogFolder, "server.log")), Does.Contain("line 49"));
        }

        [Test]
        public void Survives_A_Folder_It_Cannot_Write()
        {
            var blocked = Path.Combine(folder, "blocked");
            File.WriteAllText(blocked, "a file where the folder should be");

            var log = new ServerLog(blocked, 2, 1000);
            log.Log(LogLevel.Info, "one");
            log.Log(LogLevel.Info, "two");

            Assert.That(() => log.Dispose(), Throws.Nothing);
        }

        // Text selected in the window blocks its writes.
        [Test]
        public void Blocked_Console_Does_Not_Hold_Up_The_File()
        {
            var console = Console.Out;
            using var blocked = new BlockedWriter();
            try
            {
                Console.SetOut(blocked);
                using var log = new ServerLog(LogFolder, 3, 1024 * 1024);
                log.Log(LogLevel.Info, "one");
                Assert.That(blocked.reached.Wait(5000), Is.True);

                log.Log(LogLevel.Info, "two");

                Assert.That(() => ReadLog(0), Does.Contain("two").After(5000, 20));
                blocked.open.Set();
            }
            finally
            {
                blocked.open.Set();
                Console.SetOut(console);
            }
        }

        // A folder in the way of server.2.log stands for a file another program holds open.
        [Test]
        public void Failed_Rotation_Loses_Nothing_And_Is_Tried_Again()
        {
            Directory.CreateDirectory(PathOf(2));
            File.WriteAllText(PathOf(1), "first");
            File.WriteAllText(PathOf(3), "third");
            File.WriteAllText(PathOf(4), "fourth");

            using (var log = new ServerLog(LogFolder, 5, 100))
            {
                for (var i = 0; i < 20; i++)
                {
                    log.Log(LogLevel.Info, $"line {i}.");
                }
            }

            for (var i = 0; i < 20; i++)
            {
                Assert.That(ReadLog(0), Does.Contain($"line {i}."));
            }

            Assert.That(new[] { ReadLog(1), ReadLog(3), ReadLog(4) }, Is.EqualTo(new[] { "first", "third", "fourth" }));

            Directory.Delete(PathOf(2));
            using (var log = new ServerLog(LogFolder, 5, 100))
            {
                log.Log(LogLevel.Info, "full");
                log.Log(LogLevel.Info, "new");
            }

            Assert.That(ReadLog(0), Does.Contain("new").And.Not.Contain("full"));
            Assert.That(ReadLog(1), Does.Contain("line 19.").And.Contain("full"));
            Assert.That(new[] { ReadLog(2), ReadLog(3), ReadLog(4) }, Is.EqualTo(new[] { "first", "third", "fourth" }));
        }

        [Test]
        public void One_File_Rotates_Too()
        {
            using (var log = new ServerLog(LogFolder, 1, 20))
            {
                log.Log(LogLevel.Info, "one");
                log.Log(LogLevel.Info, "two");
            }

            Assert.That(Directory.GetFiles(LogFolder), Has.Length.EqualTo(1));
            Assert.That(ReadLog(0), Does.Contain("two").And.Not.Contain("one"));
        }

        [Test]
        public void Control_Characters_Show_As_Their_Code()
        {
            using (var log = new ServerLog(LogFolder, 3, 1024))
            {
                log.Log(LogLevel.Info, "Sam\u001b[2J\r left\n2026-01-01 00:00:00 ERROR no");
            }

            var lines = File.ReadAllLines(PathOf(0));
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[0], Does.EndWith(@"Sam\u001B[2J\u000D left"));
            Assert.That(lines[1], Is.EqualTo("    2026-01-01 00:00:00 ERROR no"), "it can't pass for a line of its own");
        }

        [Test]
        public void Time_Is_The_Same_In_Every_Culture()
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("th-TH");
                using var log = new ServerLog(LogFolder, 3, 1024);
                log.Log(LogLevel.Info, "hello");
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }

            Assert.That(ReadLog(0), Does.StartWith(DateTime.Now.ToString("yyyy-", CultureInfo.InvariantCulture)));
        }

        private string PathOf(int index)
        {
            return Path.Combine(LogFolder, index == 0 ? "server.log" : $"server.{index}.log");
        }

        // Also while the log has it open.
        private string ReadLog(int index)
        {
            using var reader = new StreamReader(new FileStream(PathOf(index), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd();
        }

        private class BlockedWriter : StringWriter
        {
            public readonly ManualResetEventSlim reached = new();
            public readonly ManualResetEventSlim open = new();

            public override void WriteLine(string value)
            {
                reached.Set();
                open.Wait();
            }
        }
    }
}
