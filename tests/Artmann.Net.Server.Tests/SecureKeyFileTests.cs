namespace Artmann.Net.Server.Tests
{
    // server.key.
    public class SecureKeyFileTests : FolderTestBase
    {
        private const int Stopped = 0;
        private const int Failed = 1;

        private string KeyPath => Path.Combine(folder, ServerKeyFile.FileName);

        [Test]
        public void Key_Is_Made_On_The_First_Run_And_Kept()
        {
            var keys = new List<byte[]>();
            var program = Program(setup => keys.Add(setup.key.PublicKey));

            Assert.That(Invoke(program, "run"), Is.EqualTo(Stopped));
            var text = File.ReadAllText(KeyPath);
            Assert.That(Invoke(program, "run"), Is.EqualTo(Stopped));

            Assert.That(keys, Has.Count.EqualTo(2));
            Assert.That(keys[1], Is.EqualTo(keys[0]));
            Assert.That(File.ReadAllText(KeyPath), Is.EqualTo(text));
        }

        [Test]
        public void Each_Server_Gets_A_Key_Of_Its_Own()
        {
            var other = Directory.CreateDirectory(Path.Combine(folder, "other")).FullName;

            Assert.That(ServerKeyFile.Load(folder).PublicKey, Is.Not.EqualTo(ServerKeyFile.Load(other).PublicKey));
        }

        // An editor ends the file with a new line.
        [Test]
        public void New_Line_After_The_Key_Is_Fine()
        {
            var key = ServerKeyFile.Load(folder);
            File.AppendAllText(KeyPath, "\r\n");

            Assert.That(ServerKeyFile.Load(folder).PublicKey, Is.EqualTo(key.PublicKey));
        }

        [Test]
        [Platform(Exclude = "Win")]
        public void Key_File_Is_For_The_Servers_User_Only()
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            ServerKeyFile.Load(folder);

            Assert.That(File.GetUnixFileMode(KeyPath), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }

        // Never replaced by a new key.
        [TestCase("")]
        [TestCase("not base64")]
        [TestCase("AQID")]
        public void Damaged_Key_File_Stops_The_Start(string text)
        {
            File.WriteAllText(KeyPath, text);
            var hasRun = false;
            var program = Program(_ => hasRun = true);

            Assert.That(() => ServerKeyFile.Load(folder), Throws.InstanceOf<ServerConfigException>()
                .With.Message.Contains(ServerKeyFile.FileName).And.Message.Contains("delete it"));
            Assert.That(Invoke(program, "run"), Is.EqualTo(Failed));
            Assert.That(Invoke(program, "config", "check"), Is.EqualTo(Failed));

            Assert.That(hasRun, Is.False);
            Assert.That(File.ReadAllText(KeyPath), Is.EqualTo(text));
        }

        // The right length, but not a key: a byte of it changed.
        [Test]
        public void Changed_Key_Stops_The_Start()
        {
            var bytes = SecureKey.Create().PrivateKey;
            bytes[5] ^= 1;
            File.WriteAllText(KeyPath, Convert.ToBase64String(bytes));

            Assert.That(() => ServerKeyFile.Load(folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(ServerKeyFile.FileName));
        }

        [Test]
        public void Config_Check_Makes_No_Key()
        {
            Assert.That(Invoke(Program(_ => { }), "config", "check"), Is.EqualTo(Stopped));

            Assert.That(Directory.GetFiles(folder), Is.Empty);
        }

        private static ServerProgram<ServerConfig> Program(Action<ServerSetup> run)
        {
            return new ServerProgram<ServerConfig>
            {
                id = "counter",
                run = (setup, _) =>
                {
                    run(setup);
                    return true;
                },
            };
        }

        private int Invoke(ServerProgram<ServerConfig> program, params string[] command)
        {
            return program.CommandLine().Parse(command.Append("--data").Append(folder).ToArray()).Invoke();
        }
    }
}
