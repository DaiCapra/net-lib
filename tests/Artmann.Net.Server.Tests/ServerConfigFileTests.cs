namespace Artmann.Net.Server.Tests
{
    public class ServerConfigFileTests : FolderTestBase
    {
        private string _path;

        [SetUp]
        public void SetPath()
        {
            _path = Path.Combine(folder, ServerConfigFile.FileName);
        }

        // The server's own fields first, then the game's.
        [Test]
        public void First_Run_Writes_Every_Key()
        {
            var result = ServerConfigFile.Load<CounterConfig>(folder);

            Assert.That(result.isNew, Is.True);
            Assert.That(File.ReadAllLines(_path), Is.EqualTo(new[]
            {
                "{",
                "  \"name\": \"Dedicated Server\",",
                "  \"port\": 7777,",
                "  \"password\": \"\",",
                "  \"adminPassword\": \"\",",
                "  \"maxPlayers\": 4,",
                "  \"maxWorldUploads\": 1,",
                "  \"pauseWhenEmpty\": true,",
                "  \"log\": {",
                "    \"level\": \"Information\",",
                "    \"maxFiles\": 5,",
                "    \"maxFileMegabytes\": 10",
                "  },",
                "  \"mode\": \"Up\",",
                "  \"world\": {",
                "    \"name\": \"Home\",",
                "    \"start\": 0",
                "  }",
                "}",
            }));
            Assert.That(Directory.GetFiles(folder), Is.EqualTo(new[] { _path }), "a temp file is left");
        }

        [Test]
        public void Written_File_Reads_Back_The_Same()
        {
            ServerConfigFile.Load<CounterConfig>(folder);
            var text = File.ReadAllText(_path);

            var read = ServerConfigFile.Load<CounterConfig>(folder);

            Assert.That(read.isNew, Is.False);
            Assert.That(read.defaulted, Is.Empty);
            Assert.That(JsonFiles.ToText(read.config), Is.EqualTo(text));
        }

        // By hand: comments, a comma too many, a number as text and a name in small letters.
        [Test]
        public void Owner_Values_Are_Read()
        {
            Write("{\n // mine\n \"port\": \"9000\", \"mode\": \"down\", \"world\": {\"start\": 12,}, \"log\": {\"level\": \"Warning\"},\n}");

            var config = ServerConfigFile.Load<CounterConfig>(folder).config;

            Assert.That(config.port, Is.EqualTo(9000));
            Assert.That(config.mode, Is.EqualTo(CountMode.Down));
            Assert.That(config.world.start, Is.EqualTo(12));
            Assert.That(config.world.name, Is.EqualTo("Home"));
            Assert.That(config.log.level, Is.EqualTo(ServerLogLevel.Warning));
        }

        // A file from an older server lacks newer keys. They take their defaults, and the
        // owner's file is left as it is.
        [Test]
        public void Missing_Keys_Take_Defaults_And_Are_Named()
        {
            const string text = "{\"port\": 9000, \"world\": {\"name\": \"Away\"}}";
            Write(text);

            var result = ServerConfigFile.Load<CounterConfig>(folder);

            Assert.That(result.defaulted, Is.EqualTo(new[] { "world.start", "name", "password", "adminPassword", "maxPlayers", "maxWorldUploads", "pauseWhenEmpty", "log", "mode" }));
            Assert.That(File.ReadAllText(_path), Is.EqualTo(text));
        }

        // A typo must not quietly leave the server open.
        [TestCase("{\n\"pasword\": \"x\"}", "'pasword' at line 2")]
        [TestCase("{\"Password\": \"x\"}", "'Password' at line 1")]
        [TestCase("{\"world\": {\n\n\"starts\": 1}}", "'world.starts' at line 3")]
        public void Unknown_Key_Stops_The_Start(string text, string where)
        {
            Write(text);

            AssertRefused(where);
        }

        [TestCase("{\"port\": 0}", "port")]
        [TestCase("{\"port\": 70000}", "port")]
        [TestCase("{\"maxPlayers\": 0}", "maxPlayers")]
        [TestCase("{\"maxPlayers\": 9}", "maxPlayers is 9, it must be 1 to 8")]
        [TestCase("{\"maxWorldUploads\": 4}", "maxWorldUploads")]
        [TestCase("{\"name\": \"\"}", "name")]
        [TestCase("{\"password\": null}", "password")]
        [TestCase("{\"log\": null}", "log must be a section")]
        [TestCase("{\"log\": {\"level\": 99}}", "log.level is 99")]
        [TestCase("{\"log\": {\"maxFiles\": 0}}", "log.maxFiles")]
        [TestCase("{\"log\": {\"maxFileMegabytes\": 0}}", "log.maxFileMegabytes")]
        [TestCase("{\"world\": {\"start\": -1}}", "world.start")]
        public void Value_Out_Of_Range_Stops_The_Start(string text, string message)
        {
            Write(text);

            AssertRefused(message);
        }

        [TestCase("{\"port\": \"many\"}", "Path 'port'")]
        [TestCase("{\"world\": {\"start\": true}}", "Path 'world.start'")]
        [TestCase("{\"mode\": \"Sideways\"}", "Path 'mode'")]
        [TestCase("{\"port\": 7777,\n \"name\": }", "at line 2")]
        [TestCase("[1, 2]", "at line 1")]
        [TestCase("", "at line 1")]
        public void Broken_File_Says_Where(string text, string where)
        {
            Write(text);

            AssertRefused(where);
        }

        [Test]
        public void Save_Key_Keeps_Hand_Edits()
        {
            var config = ServerConfigFile.Load<CounterConfig>(folder).config;
            Write("{\"port\": 1, \"port\": 9000, \"name\": \"Edited By Hand\", \"mode\": \"Up\"}");

            config.mode = CountMode.Down;
            ServerConfigFile.SaveKey(folder, config, nameof(config.mode));

            var loaded = ServerConfigFile.Load<CounterConfig>(folder).config;
            Assert.That(loaded.name, Is.EqualTo("Edited By Hand"));
            Assert.That(loaded.port, Is.EqualTo(9000));
            Assert.That(loaded.mode, Is.EqualTo(CountMode.Down));
        }

        [Test]
        public void Save_Key_Writes_A_Missing_File_Whole()
        {
            ServerConfigFile.SaveKey(folder, new CounterConfig { mode = CountMode.Down }, "mode");

            Assert.That(ServerConfigFile.Load<CounterConfig>(folder).defaulted, Is.Empty);
        }

        // It would stop the next start as unknown.
        [TestCase("world.start")]
        [TestCase("Mode")]
        public void Save_Key_Refuses_A_Key_That_Is_Not_In_The_Config(string key)
        {
            var config = ServerConfigFile.Load<CounterConfig>(folder).config;

            Assert.That(() => ServerConfigFile.SaveKey(folder, config, key), Throws.ArgumentException);

            Assert.That(ServerConfigFile.Load<CounterConfig>(folder).defaulted, Is.Empty);
        }

        [Test]
        public void Dictionary_Takes_The_Owners_Own_Keys()
        {
            Write("{\"prices\": {\"sword\": 5}}");

            var result = ServerConfigFile.Load<ShopConfig>(folder);

            Assert.That(result.config.prices, Is.EqualTo(new Dictionary<string, int> { ["sword"] = 5 }));
            Assert.That(result.defaulted, Has.None.Contains("prices"));
        }

        private void Write(string text)
        {
            File.WriteAllText(_path, text);
        }

        private void AssertRefused(string message)
        {
            Assert.That(() => ServerConfigFile.Load<CounterConfig>(folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(message));
        }

        private enum CountMode
        {
            Up,
            Down,
        }

        // A game's own part of server.json.
        private class CounterConfig : ServerConfig
        {
            public CountMode mode = CountMode.Up;
            public CounterWorld world = new();

            public override void Check()
            {
                base.Check();
                ConfigCheck.Section("world", world);
                ConfigCheck.Range("world.start", world.start, 0, 100);
            }
        }

        private class ShopConfig : ServerConfig
        {
            public Dictionary<string, int> prices = new() { ["bread"] = 1 };
        }

        private class CounterWorld
        {
            public string name = "Home";
            public int start;
        }
    }
}
