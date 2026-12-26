namespace Artmann.Net.Server.Tests
{
    // bans.json and admins.json.
    public class ServerFilesTests
    {
        private static readonly byte[] First = { 1, 2, 3 };
        private static readonly byte[] Second = { 4, 5, 6 };

        private string _folder;

        [SetUp]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "net-server-files-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void RemoveFolder()
        {
            Directory.Delete(_folder, recursive: true);
        }

        [Test]
        public void No_File_Bans_Nobody_And_Writes_Nothing()
        {
            var bans = BanFile.Load(_folder);

            Assert.That(bans.IsBanned("1.2.3.4"), Is.False);
            Assert.That(Directory.GetFiles(_folder), Is.Empty);
        }

        [Test]
        public void Ban_Lasts_Into_The_Next_Start()
        {
            BanFile.Load(_folder).Ban("1.2.3.4");

            var bans = BanFile.Load(_folder);

            Assert.That(bans.IsBanned("1.2.3.4"), Is.True);
            Assert.That(bans.Addresses, Is.EqualTo(new[] { "1.2.3.4" }));
        }

        [Test]
        public void Ban_Is_Added_Once()
        {
            var bans = BanFile.Load(_folder);

            bans.Ban("1.2.3.4");
            bans.Ban("1.2.3.4");

            Assert.That(BanFile.Load(_folder).Addresses.Count, Is.EqualTo(1));
        }

        [Test]
        public void Unban_Lasts_Into_The_Next_Start()
        {
            var bans = BanFile.Load(_folder);
            bans.Ban("1.2.3.4");

            Assert.That(bans.Unban("1.2.3.4"), Is.True);
            Assert.That(bans.Unban("5.6.7.8"), Is.False);
            Assert.That(BanFile.Load(_folder).IsBanned("1.2.3.4"), Is.False);
        }

        [Test]
        public void Broken_Ban_File_Stops_The_Start()
        {
            Write(BanFile.FileName, "{\"addresses\": [");

            Assert.That(() => BanFile.Load(_folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(BanFile.FileName));
        }

        [TestCase("")]
        [TestCase("{}")]
        [TestCase("{\"addresses\": null}")]
        public void Ban_File_Without_A_List_Bans_Nobody(string text)
        {
            Write(BanFile.FileName, text);

            Assert.That(BanFile.Load(_folder).Addresses, Is.Empty);
        }

        [Test]
        public void Failed_Ban_Write_Leaves_Memory_As_It_Was()
        {
            // A folder where the file belongs: the write can't land.
            Directory.CreateDirectory(Path.Combine(_folder, BanFile.FileName));
            var bans = BanFile.Load(_folder);

            Assert.That(() => bans.Ban("10.0.0.1"), Throws.InstanceOf<Exception>());

            Assert.That(bans.IsBanned("10.0.0.1"), Is.False);
        }

        // The files as servers have written them until now.
        [Test]
        public void Files_Keep_Their_Shape()
        {
            BanFile.Load(_folder).Ban("1.2.3.4");
            AdminFile.Load(_folder).Add("Zoë", First);

            Assert.That(Lines(BanFile.FileName), Is.EqualTo(new[] { "{", "  \"addresses\": [", "    \"1.2.3.4\"", "  ]", "}" }));
            Assert.That(Lines(AdminFile.FileName), Is.EqualTo(new[]
            {
                "{", "  \"admins\": [", "    {", "      \"name\": \"Zoë\",", "      \"key\": \"AQID\"", "    }", "  ]", "}",
            }));
        }

        [Test]
        public void Same_Name_Promotion_Keeps_The_First_Key()
        {
            var admins = AdminFile.Load(_folder);
            admins.Add("Bob", First);
            admins.Add("bob", Second);

            Assert.That(admins.Admins, Has.Count.EqualTo(2));
            Assert.That(AdminFile.Load(_folder).Keys, Has.Count.EqualTo(2));
        }

        [Test]
        public void Remove_Key_Takes_Only_That_Entry()
        {
            var admins = AdminFile.Load(_folder);
            admins.Add("Bob", First);
            admins.Add("Bob", Second);

            Assert.That(admins.RemoveKey(First), Is.True);

            Assert.That(AdminFile.Load(_folder).Keys.Single(), Is.EqualTo(Second));
            Assert.That(admins.RemoveKey(First), Is.False);
        }

        [Test]
        public void Failed_Admin_Write_Leaves_Memory_As_It_Was()
        {
            Directory.CreateDirectory(Path.Combine(_folder, AdminFile.FileName));
            var admins = AdminFile.Load(_folder);

            Assert.That(() => admins.Add("Sam", First), Throws.InstanceOf<Exception>());

            Assert.That(admins.Admins, Is.Empty);
            Assert.That(admins.Keys, Is.Empty);
        }

        [TestCase("{ \"admins\": [ null ] }")]
        [TestCase("{ \"admins\": [ { \"name\": \"Sam\", \"key\": \"not base64\" } ] }")]
        [TestCase("{ \"admins\": ")]
        public void Broken_Admin_File_Is_A_Config_Error(string text)
        {
            Write(AdminFile.FileName, text);

            Assert.That(() => AdminFile.Load(_folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(AdminFile.FileName));
        }

        private void Write(string file, string text)
        {
            File.WriteAllText(Path.Combine(_folder, file), text);
        }

        private string[] Lines(string file)
        {
            return File.ReadAllLines(Path.Combine(_folder, file));
        }
    }
}
