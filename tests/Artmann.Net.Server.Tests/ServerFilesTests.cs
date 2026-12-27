namespace Artmann.Net.Server.Tests
{
    // bans.json and admins.json.
    public class ServerFilesTests : FolderTestBase
    {
        // The public key whose private key is 1, so the file with it is always the same.
        private const string FirstText = "BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfU=";

        private static readonly byte[] First = Convert.FromBase64String(FirstText);
        private static readonly byte[] Second = new PasswordProof().NewAdminKeys().publicKey;

        [Test]
        public void No_File_Bans_Nobody_And_Writes_Nothing()
        {
            var bans = BanFile.Load(folder);

            Assert.That(bans.IsBanned("1.2.3.4"), Is.False);
            Assert.That(Directory.GetFiles(folder), Is.Empty);
        }

        [Test]
        public void Ban_Lasts_Into_The_Next_Start()
        {
            BanFile.Load(folder).Ban("1.2.3.4");

            var bans = BanFile.Load(folder);

            Assert.That(bans.IsBanned("1.2.3.4"), Is.True);
            Assert.That(bans.Addresses, Is.EqualTo(new[] { "1.2.3.4" }));
        }

        [Test]
        public void Ban_Is_Added_Once()
        {
            var bans = BanFile.Load(folder);

            bans.Ban("1.2.3.4");
            bans.Ban("1.2.3.4");

            Assert.That(BanFile.Load(folder).Addresses.Count, Is.EqualTo(1));
        }

        [Test]
        public void Unban_Lasts_Into_The_Next_Start()
        {
            var bans = BanFile.Load(folder);
            bans.Ban("1.2.3.4");

            Assert.That(bans.Unban("1.2.3.4"), Is.True);
            Assert.That(bans.Unban("5.6.7.8"), Is.False);
            Assert.That(BanFile.Load(folder).IsBanned("1.2.3.4"), Is.False);
        }

        [Test]
        public void Broken_Ban_File_Stops_The_Start()
        {
            Write(BanFile.FileName, "{\"addresses\": [");

            Assert.That(() => BanFile.Load(folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(BanFile.FileName));
        }

        [TestCase("{\"addresses\": [null]}")]
        [TestCase("{\"addresses\": [\" \"]}")]
        [TestCase("{\"address\": [\"1.2.3.4\"]}")]
        [TestCase("{\"addresses\": [\"1.2.3.0/24\"]}")]
        [TestCase("{\"addresses\": [\"1.2.3.4/64\"]}")]
        [TestCase("{\"addresses\": [\"2001:db8::/48\"]}")]
        [TestCase("{\"addresses\": [\"player/64\"]}")]
        [TestCase("{\"addresses\": [\"1.2.3.4 5.6.7.8\"]}")]
        public void Wrong_Ban_File_Stops_The_Start(string text)
        {
            Write(BanFile.FileName, text);

            Assert.That(() => BanFile.Load(folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(BanFile.FileName));
        }

        // As an owner writes them by hand.
        [TestCase("1.2.3.4 ", "1.2.3.4")]
        [TestCase("::ffff:1.2.3.4", "1.2.3.4")]
        [TestCase("2001:DB8::1", "2001:db8::1")]
        [TestCase("2001:0db8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
        [TestCase("2001:db8::/64", "2001:db8::1")]
        [TestCase("76561198000000000", "76561198000000000")]
        public void Hand_Written_Ban_Counts(string written, string address)
        {
            Write(BanFile.FileName, $"{{\"addresses\": [\"{written}\", \"{address}\"]}}");

            var bans = BanFile.Load(folder);

            Assert.That(bans.IsBanned(address), Is.True);
            Assert.That(bans.Addresses, Has.Count.EqualTo(1));
        }

        // A player can take any address of theirs.
        [TestCase("2001:db8:1:2::9")]
        [TestCase("2001:db8:1:2::/64")]
        public void Ban_Of_An_IPv6_Player_Covers_Their_Network(string unban)
        {
            BanFile.Load(folder).Ban("2001:db8:1:2:3:4:5:6");

            var bans = BanFile.Load(folder);
            Assert.That(bans.Addresses, Is.EqualTo(new[] { "2001:db8:1:2::/64" }));
            Assert.That(bans.IsBanned("2001:db8:1:2::7"), Is.True);
            Assert.That(bans.IsBanned("2001:db8:1:2::/64"), Is.True);
            Assert.That(bans.IsBanned("2001:db8:1:3::7"), Is.False);

            Assert.That(bans.Unban(unban), Is.True);
            Assert.That(BanFile.Load(folder).Addresses, Is.Empty);
        }

        [Test]
        public void Ban_Of_A_Link_Local_Player_Covers_Only_Them()
        {
            BanFile.Load(folder).Ban("fe80::1%12");

            var bans = BanFile.Load(folder);

            Assert.That(bans.Addresses, Is.EqualTo(new[] { "fe80::1" }));
            Assert.That(bans.IsBanned("fe80::1%7"), Is.True);
            Assert.That(bans.IsBanned("fe80::2%12"), Is.False);
        }

        // Passwords and admin keys are in them. A mode the owner chose stays.
        [Test]
        [Platform(Exclude = "Win")]
        public void Written_File_Is_For_The_Servers_User_Only()
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            var path = Path.Combine(folder, BanFile.FileName);
            var bans = BanFile.Load(folder);
            bans.Ban("1.2.3.4");
            Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));

            var chosen = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
            File.SetUnixFileMode(path, chosen);
            bans.Ban("5.6.7.8");
            Assert.That(File.GetUnixFileMode(path), Is.EqualTo(chosen));
        }

        // Left by a write that was cut off.
        [Test]
        public void Old_Temp_File_Does_Not_Stop_A_Write()
        {
            Write(BanFile.FileName + ".tmp", "{\"addr");

            BanFile.Load(folder).Ban("1.2.3.4");

            Assert.That(BanFile.Load(folder).IsBanned("1.2.3.4"), Is.True);
            Assert.That(Directory.GetFiles(folder), Has.Length.EqualTo(1));
        }

        // It would hold the secrets of the file.
        [Test]
        public void Failed_Write_Leaves_No_Temp_File()
        {
            Directory.CreateDirectory(Path.Combine(folder, BanFile.FileName));

            Assert.That(() => BanFile.Load(folder).Ban("1.2.3.4"), Throws.InstanceOf<Exception>());

            Assert.That(Directory.GetFiles(folder), Is.Empty);
        }

        [TestCase("")]
        [TestCase("{}")]
        [TestCase("{\"addresses\": null}")]
        public void Ban_File_Without_A_List_Bans_Nobody(string text)
        {
            Write(BanFile.FileName, text);

            Assert.That(BanFile.Load(folder).Addresses, Is.Empty);
        }

        [Test]
        public void Failed_Ban_Write_Leaves_Memory_As_It_Was()
        {
            // A folder where the file belongs: the write can't land.
            Directory.CreateDirectory(Path.Combine(folder, BanFile.FileName));
            var bans = BanFile.Load(folder);

            Assert.That(() => bans.Ban("10.0.0.1"), Throws.InstanceOf<Exception>());

            Assert.That(bans.IsBanned("10.0.0.1"), Is.False);
        }

        // The files as servers have written them until now.
        [Test]
        public void Files_Keep_Their_Shape()
        {
            BanFile.Load(folder).Ban("1.2.3.4");
            AdminFile.Load(folder).Add("Zoë", First);

            Assert.That(Lines(BanFile.FileName), Is.EqualTo(new[] { "{", "  \"addresses\": [", "    \"1.2.3.4\"", "  ]", "}" }));
            Assert.That(Lines(AdminFile.FileName), Is.EqualTo(new[]
            {
                "{", "  \"admins\": [", "    {", "      \"name\": \"Zoë\",", $"      \"key\": \"{FirstText}\"", "    }", "  ]", "}",
            }));
        }

        [Test]
        public void Same_Name_Promotion_Keeps_The_First_Key()
        {
            var admins = AdminFile.Load(folder);
            admins.Add("Bob", First);
            admins.Add("bob", Second);

            Assert.That(admins.Admins, Has.Count.EqualTo(2));
            Assert.That(AdminFile.Load(folder).Keys, Has.Count.EqualTo(2));
        }

        [Test]
        public void Remove_Key_Takes_Only_That_Entry()
        {
            var admins = AdminFile.Load(folder);
            admins.Add("Bob", First);
            admins.Add("Bob", Second);

            Assert.That(admins.RemoveKeys(new[] { First }), Is.True);

            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(Second));
            Assert.That(admins.RemoveKeys(new[] { First }), Is.False);
        }

        // The decoder skips white space, so the player logs in with it.
        [Test]
        public void Hand_Edited_Admin_Key_Can_Be_Removed()
        {
            Write(AdminFile.FileName, $"{{ \"admins\": [ {{ \"name\": \"Sam\", \"key\": \"{FirstText} \" }} ] }}");
            var admins = AdminFile.Load(folder);
            Assert.That(admins.Keys.Single(), Is.EqualTo(First));

            Assert.That(admins.RemoveKeys(new[] { First }), Is.True);

            Assert.That(AdminFile.Load(folder).Admins, Is.Empty);
        }

        [Test]
        public void Failed_Admin_Write_Leaves_Memory_As_It_Was()
        {
            Directory.CreateDirectory(Path.Combine(folder, AdminFile.FileName));
            var admins = AdminFile.Load(folder);

            Assert.That(() => admins.Add("Sam", First), Throws.InstanceOf<Exception>());

            Assert.That(admins.Admins, Is.Empty);
            Assert.That(admins.Keys, Is.Empty);
        }

        [TestCase("{ \"admins\": [ null ] }")]
        [TestCase("{ \"admins\": [ { \"name\": \"Sam\", \"key\": \"not base64\" } ] }")]
        [TestCase("{ \"admins\": ")]
        [TestCase("{ \"admins\": [ { \"name\": \"Sam\" } ] }")]
        [TestCase("{ \"admins\": [ { \"name\": \"Sam\", \"key\": \"\" } ] }")]
        [TestCase("{ \"admins\": [ { \"name\": \"Sam\", \"key\": \"AQID\" } ] }")]
        [TestCase("{ \"admins\": [ { \"key\": \"BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfU=\" } ] }")]
        [TestCase("{ \"admins\": [ { \"name\": \" \", \"key\": \"BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfU=\" } ] }")]
        [TestCase("{ \"admin\": [] }")]
        public void Broken_Admin_File_Is_A_Config_Error(string text)
        {
            Write(AdminFile.FileName, text);

            Assert.That(() => AdminFile.Load(folder), Throws.InstanceOf<ServerConfigException>().With.Message.Contains(AdminFile.FileName));
        }

        // The 32 random bytes of older versions, what isn't base64, and a point off the curve.
        [TestCase("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=")]
        [TestCase("not base64")]
        [TestCase("")]
        [TestCase("BAEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=")]
        public void Admin_Key_Of_An_Older_Version_Is_Told_What_To_Do(string key)
        {
            Write(AdminFile.FileName, $"{{ \"admins\": [ {{ \"name\": \"Sam\", \"key\": \"{key}\" }} ] }}");

            Assert.That(() => AdminFile.Load(folder), Throws.InstanceOf<ServerConfigException>()
                .With.Message.Contains("'Sam'").And.Message.Contains("remove them and promote the players again"));
        }

        private void Write(string file, string text)
        {
            File.WriteAllText(Path.Combine(folder, file), text);
        }

        private string[] Lines(string file)
        {
            return File.ReadAllLines(Path.Combine(folder, file));
        }
    }
}
