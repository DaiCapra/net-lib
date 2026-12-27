namespace Artmann.Net.Tests
{
    public class KnownServersTests
    {
        private static readonly byte[] Key = SecureKey.Create().PublicKey;
        private static readonly byte[] OtherKey = SecureKey.Create().PublicKey;

        private string _folder;
        private string _path;

        [SetUp]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "net-known-servers-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            _path = Path.Combine(_folder, "servers.json");
        }

        [TearDown]
        public void RemoveFolder()
        {
            Directory.Delete(_folder, recursive: true);
        }

        [Test]
        public void Remembered_Key_Is_There_After_A_Restart()
        {
            var servers = new KnownServers(_path);
            servers.Remember("example.com:7777", Key);
            servers.Remember("[::1]:7777", OtherKey);
            var reloaded = new KnownServers(_path);

            Assert.That(servers.KeyOf("example.com:7777"), Is.EqualTo(Key));
            Assert.That(reloaded.KeyOf("example.com:7777"), Is.EqualTo(Key));
            Assert.That(reloaded.KeyOf("[::1]:7777"), Is.EqualTo(OtherKey));
            Assert.That(reloaded.WasDamaged, Is.False);
            Assert.That(Directory.GetFiles(_folder), Is.EquivalentTo(new[] { _path, _path + ".lock" }));
        }

        [Test]
        public void Unknown_Server_Has_No_Key()
        {
            Assert.That(new KnownServers(_path).KeyOf("example.com:7777"), Is.Null);
        }

        [Test]
        public void Later_Key_Takes_The_Place_Of_The_First()
        {
            var servers = new KnownServers(_path);
            servers.Remember("a:1", Key);
            servers.Remember("a:1", OtherKey);

            Assert.That(new KnownServers(_path).KeyOf("a:1"), Is.EqualTo(OtherKey));
        }

        [Test]
        public void Forgotten_Server_Stays_Forgotten()
        {
            var servers = new KnownServers(_path);
            servers.Remember("a:1", Key);
            servers.Remember("b:1", Key);
            servers.Forget("a:1");
            servers.Forget("never met");

            Assert.That(servers.KeyOf("a:1"), Is.Null);
            Assert.That(new KnownServers(_path).KeyOf("a:1"), Is.Null);
            Assert.That(new KnownServers(_path).KeyOf("b:1"), Is.EqualTo(Key));
        }

        [TestCase("")]
        [TestCase("null")]
        [TestCase("{ \"a:1\": ")]
        [TestCase("[1, 2]")]
        [TestCase("{ \"a:1\": \"not base64!\" }")]
        [TestCase("{ \"a:1\": 5 }")]
        public void Damaged_File_Is_Told_And_Kept_Aside(string text)
        {
            File.WriteAllText(_path, text);
            var servers = new KnownServers(_path);

            Assert.That(servers.WasDamaged, Is.True);
            Assert.That(servers.KeyOf("a:1"), Is.Null);
            Assert.That(File.Exists(_path), Is.False);
            Assert.That(File.ReadAllText(_path + ".bad"), Is.EqualTo(text));

            servers.Remember("a:1", Key);
            var reloaded = new KnownServers(_path);
            Assert.That(reloaded.KeyOf("a:1"), Is.EqualTo(Key));
            Assert.That(reloaded.WasDamaged, Is.False);
        }

        [Test]
        public void Bad_Entry_Is_Left_Out_And_The_Others_Are_Kept()
        {
            var good = Convert.ToBase64String(Key);
            File.WriteAllText(_path, $$"""{ "a:1": null, "b:1": "AQID", "c:1": "{{good}}" }""");
            var servers = new KnownServers(_path);

            Assert.That(servers.WasDamaged, Is.True);
            Assert.That(servers.KeyOf("a:1"), Is.Null);
            Assert.That(servers.KeyOf("b:1"), Is.Null);
            Assert.That(servers.KeyOf("c:1"), Is.EqualTo(Key));
        }

        [Test]
        public void File_That_Cannot_Be_Read_Is_Not_Taken_For_An_Empty_One()
        {
            new KnownServers(_path).Remember("a:1", Key);
            using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.That(() => new KnownServers(_path), Throws.InstanceOf<IOException>());
            }

            Assert.That(new KnownServers(_path).KeyOf("a:1"), Is.EqualTo(Key));
        }

        [Test]
        public void File_Locked_Later_Is_Not_Overwritten()
        {
            var servers = new KnownServers(_path);
            servers.Remember("a:1", Key);
            using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.That(() => servers.Remember("b:1", OtherKey), Throws.InstanceOf<IOException>());
            }

            Assert.That(servers.KeyOf("a:1"), Is.EqualTo(Key));
            Assert.That(servers.KeyOf("b:1"), Is.Null);
            Assert.That(new KnownServers(_path).KeyOf("a:1"), Is.EqualTo(Key));
        }

        [Test]
        public void File_Locked_For_A_Moment_Is_Waited_For()
        {
            new KnownServers(_path).Remember("a:1", Key);
            var held = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var release = Task.Run(async () =>
            {
                await Task.Delay(50);
                held.Dispose();
            });

            Assert.That(new KnownServers(_path).KeyOf("a:1"), Is.EqualTo(Key));
            release.Wait();
        }

        [Test]
        public void Two_Games_Keep_Each_Others_Keys()
        {
            var first = new KnownServers(_path);
            var second = new KnownServers(_path);
            first.Remember("a:1", Key);
            second.Remember("b:1", OtherKey);
            first.Forget("never met");
            var reloaded = new KnownServers(_path);

            Assert.That(reloaded.KeyOf("a:1"), Is.EqualTo(Key));
            Assert.That(reloaded.KeyOf("b:1"), Is.EqualTo(OtherKey));
            Assert.That(first.KeyOf("b:1"), Is.EqualTo(OtherKey));
        }

        [Test]
        public void Games_Writing_At_Once_Lose_Nothing()
        {
            var writers = Enumerable.Range(0, 4).Select(game => Task.Run(() =>
            {
                var servers = new KnownServers(_path);
                for (var i = 0; i < 5; i++)
                {
                    RetryBusy(() => servers.Remember($"server{game}-{i}", Key));
                }
            })).ToArray();
            Task.WaitAll(writers);

            var reloaded = new KnownServers(_path);
            var kept = Enumerable.Range(0, 20).Count(n => reloaded.KeyOf($"server{n / 5}-{n % 5}") != null);
            Assert.That(kept, Is.EqualTo(20));
        }

        [TestCase("example.com:7777", " Example.COM:7777 ")]
        [TestCase("example.com:7777", "example.com.:7777")]
        [TestCase("example.com:7777", "example.com:07777")]
        [TestCase("example.com", "EXAMPLE.com.")]
        [TestCase("[::1]:7777", "[0:0:0:0:0:0:0:1]:7777")]
        [TestCase("[2001:db8::a]:1", "[2001:DB8:0::A]:1")]
        [TestCase("::1", "[::1]")]
        [TestCase("1.2.3.4:5", "[::ffff:1.2.3.4]:5")]
        [TestCase("STEAM", "steam")]
        public void One_Address_Spelled_Two_Ways_Is_One_Server(string first, string second)
        {
            var servers = new KnownServers(_path);
            servers.Remember(first, Key);

            Assert.That(servers.KeyOf(second), Is.EqualTo(Key));
            servers.Forget(second);
            Assert.That(servers.KeyOf(first), Is.Null);
        }

        [TestCase("a:1", "a:2")]
        [TestCase("a", "a:1")]
        [TestCase("::1", "[::]:1")]
        [TestCase("10", "0.0.0.10")]
        [TestCase("76561198000000001", "76561198000000002")]
        public void Other_Addresses_Are_Other_Servers(string first, string second)
        {
            var servers = new KnownServers(_path);
            servers.Remember(first, Key);

            Assert.That(servers.KeyOf(second), Is.Null);
        }

        [Test]
        public void Missing_Folder_Is_Made()
        {
            var path = Path.Combine(_folder, "deeper", "servers.json");
            new KnownServers(path).Remember("a:1", Key);

            Assert.That(new KnownServers(path).KeyOf("a:1"), Is.EqualTo(Key));
        }

        [Test]
        public void Bytes_That_Are_No_Key_Are_Not_Taken()
        {
            var servers = new KnownServers(_path);

            Assert.That(() => servers.Remember("a:1", null), Throws.ArgumentNullException);
            Assert.That(() => servers.Remember("a:1", Key[..^1]), Throws.ArgumentException);
            Assert.That(() => servers.Remember("a:1", new byte[Key.Length]), Throws.ArgumentException);
            Assert.That(File.Exists(_path), Is.False);
        }

        // The library waits only a moment for its turn, and this many writers can take longer.
        private static void RetryBusy(Action action)
        {
            for (var tries = 1; ; tries++)
            {
                try
                {
                    action();
                    return;
                }
                catch (Exception e) when (tries < 50 && e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
