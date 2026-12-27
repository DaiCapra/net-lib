using System.Text.Json.Nodes;

namespace Artmann.Net.Server.Tests
{
    public class ServerAdminTests : ServerTestBase
    {
        private const string AdminPassword = "boss";

        [SetUp]
        public void Listen()
        {
            setup.config.adminPassword = AdminPassword;
            server.Listen();
        }

        [Test]
        public void Status_Tells_World_And_Players()
        {
            Join();

            var result = Admin.Execute("status", null);

            var status = (JsonObject)result.data;
            Assert.That(result.ok, Is.True);
            Assert.That(status.Select(field => field.Key), Is.EqualTo(new[] { "name", "value", "players", "maxPlayers", "port", "uptimeSeconds", "memoryMegabytes" }));
            Assert.That((int)status["players"], Is.EqualTo(1));
            Assert.That((int)status["port"], Is.EqualTo(server.Port));
            Assert.That(result.message, Does.StartWith($"{setup.config.name}: at {game.world.value}, 1/4 players, port {server.Port}, up 00:00:"));
        }

        [Test]
        public void Players_Lists_Name_And_Address()
        {
            var client = Join();

            var players = (List<PlayerEntry>)Admin.Execute("players", null).data;

            Assert.That(players.Single().id, Is.EqualTo(client.PlayerId));
            Assert.That(players.Single().address, Does.StartWith("127.0.0.1"));
        }

        [TestCase("Client")]
        [TestCase("client")]
        public void Kick_By_Name(string name)
        {
            var client = Join();

            Assert.That(Admin.Execute("kick", name).ok, Is.True);
            Frames(() => client.State == NetClientState.Disconnected);

            Assert.That(game.Session.Players, Is.Empty);
        }

        [Test]
        public void Kick_By_Id()
        {
            var client = Join();

            Assert.That(Admin.Execute("kick", client.PlayerId.ToString()).ok, Is.True);
            Frames(() => game.Session.Players.Count == 0);
        }

        [Test]
        public void Unknown_Player_Is_Refused()
        {
            var result = Admin.Execute("kick", "nobody");

            Assert.That(result.ok, Is.False);
            Assert.That(result.message, Does.Contain("nobody"));
        }

        [Test]
        public void Ban_Lasts_And_Unban_Lifts_It()
        {
            Join();

            Assert.That(Admin.Execute("ban", "Client").ok, Is.True);
            Frames(() => game.Session.Players.Count == 0);
            Assert.That(BanFile.Load(folder).IsBanned("127.0.0.1"), Is.True);

            Assert.That(Admin.Execute("unban", "127.0.0.1").ok, Is.True);
            Assert.That(BanFile.Load(folder).IsBanned("127.0.0.1"), Is.False);
            Assert.That(Admin.Execute("unban", "127.0.0.1").ok, Is.False);
        }

        // The player's game keeps the key, so a promoted player is admin again on the next join.
        [Test]
        public void Promoted_Player_Is_Admin_On_The_Next_Join()
        {
            var client = Join();
            var (key, publicKey) = Promoted(client, "Client");
            Assert.That(AdminFile.Load(folder).Admins.Single().name, Is.EqualTo("Client"));

            // What the file holds can't log in, and is all it holds.
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(publicKey));
            Assert.That(new PasswordProof().TrySignAdmin(publicKey, new byte[16], null, out _, out _), Is.False);

            client.Disconnect();
            var again = Join();
            again.LoginAdminKey(key);
            Frames(() => again.IsAdmin);
        }

        [Test]
        public void Promoting_Again_Is_One_Write()
        {
            var client = Join();
            var oldKey = Promoted(client, "Client").publicKey;
            var renames = new List<string>();
            var end = new ManualResetEventSlim();
            using var watcher = new FileSystemWatcher(folder);
            watcher.Renamed += (_, change) => renames.Add(change.Name);
            watcher.Created += (_, change) =>
            {
                if (change.Name == "end")
                {
                    end.Set();
                }
            };
            watcher.EnableRaisingEvents = true;

            Promoted(client, "Client");

            // Changes are told in order, so after this one every write has been.
            File.WriteAllText(Path.Combine(folder, "end"), "");
            Assert.That(end.Wait(10000), Is.True);
            Assert.That(renames, Is.EqualTo(new[] { AdminFile.FileName }));
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(setup.admins.Keys.Single()).And.Not.EqualTo(oldKey));
        }

        [Test]
        public void Failed_Write_Of_A_Second_Promotion_Keeps_The_First()
        {
            var client = Join();
            var key = Promoted(client, "Client").publicKey;

            // A folder where the new file is written first: the write fails, the old file stays.
            Directory.CreateDirectory(Path.Combine(folder, AdminFile.FileName + ".tmp"));
            Assert.That(Admin.Execute("promote", "Client").ok, Is.True);
            Frames(() => logger.lines.Any(line => line.StartsWith("Error") && line.Contains(AdminFile.FileName)));

            Assert.That(client.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(setup.admins.Keys.Single(), Is.EqualTo(key));
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(key));

            // The entry is still theirs, so demote finds it.
            Directory.Delete(Path.Combine(folder, AdminFile.FileName + ".tmp"));
            Assert.That(Admin.Execute("demote", "Client").ok, Is.True);
            Assert.That(AdminFile.Load(folder).Admins, Is.Empty);
        }

        // Nothing is written for a player who was demoted before their key came.
        [Test]
        public void Demotion_Right_After_The_Promotion_Leaves_No_Entry()
        {
            var client = Join();
            var isDemoted = false;
            var hasKey = false;
            client.AdminChanged += state =>
            {
                hasKey |= state.key != null;
                isDemoted |= !state.isAdmin;
            };

            Admin.Execute("promote", "Client");
            Assert.That(Admin.Execute("demote", "Client").ok, Is.True);
            Frames(() => isDemoted);
            var isRefused = false;
            client.AdminChanged += state => isRefused |= state.isKeyLogin && !state.isAdmin;

            // Behind the promotion's key, so once this is refused the server has read that one too.
            client.LoginAdminKey(new PasswordProof().NewAdminKeys().privateKey);
            Frames(() => isRefused);

            Assert.That(setup.admins.Admins, Is.Empty);
            Assert.That(hasKey, Is.False);
        }

        // The game can promote on its own, and the file would be refused at the next start.
        [Test]
        public void Key_Of_A_Player_Without_A_Name_Is_Not_Written()
        {
            var client = Join("");

            Assert.That(Admin.KeyGiven(client.PlayerId, new PasswordProof().NewAdminKeys().publicKey), Is.False);

            Assert.That(setup.admins.Admins, Is.Empty);
        }

        [Test]
        public void Demoted_Player_Loses_Admin_Now_And_Later()
        {
            var client = Join();
            var isKeyRefused = false;
            client.AdminChanged += state => isKeyRefused |= state.isKeyLogin && !state.isAdmin;
            var key = Promoted(client, "Client").privateKey;

            Assert.That(Admin.Execute("demote", "Client").ok, Is.True);
            Frames(() => !client.IsAdmin);
            Assert.That(AdminFile.Load(folder).Admins, Is.Empty);

            client.LoginAdminKey(key);
            Frames(() => isKeyRefused);
        }

        // The key tells who it is, not the name they were promoted with.
        [TestCase("Bobby")]
        [TestCase("Bob")]
        public void Demote_Of_A_Renamed_Admin_Takes_Their_Key(string who)
        {
            var other = Join("Sam");
            Promoted(other, "Sam");
            var key = Promoted(Join("Bob"), "Bob").privateKey;
            var renamed = Join("Bobby");
            renamed.LoginAdminKey(key);
            Frames(() => renamed.IsAdmin);
            Admin.Execute("kick", "Bob");
            Frames(() => game.Session.Players.Count == 2);

            Assert.That(Admin.Execute("demote", who).ok, Is.True);
            Frames(() => !renamed.IsAdmin);

            Assert.That(AdminFile.Load(folder).Admins.Select(entry => entry.name), Is.EqualTo(new[] { "Sam" }));
            Assert.That(other.IsAdmin, Is.True);
        }

        [Test]
        public void Promoting_On_A_Later_Join_Replaces_The_Key()
        {
            var first = Join("Bob");
            var (key, publicKey) = Promoted(first, "Bob");
            first.Disconnect();
            Frames(() => game.Session.Players.Count == 0);
            var again = Join("Bob");
            again.LoginAdminKey(key);
            Frames(() => again.IsAdmin);

            var newKey = Promoted(again, "Bob").publicKey;

            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(newKey).And.Not.EqualTo(publicKey));
        }

        // One is admin by the password: only the name tells their entry, and the other is on with theirs.
        [Test]
        public void Demote_Leaves_Another_Admin_Of_The_Same_Name()
        {
            var promoted = Join("Bob");
            var key = Promoted(promoted, "Bob").publicKey;
            var byPassword = Join("bob");
            byPassword.LoginAdmin(AdminPassword);
            Frames(() => byPassword.IsAdmin);

            var byName = Admin.Execute("demote", "Bob");
            Assert.That(byName.ok, Is.False);
            Assert.That(byName.message, Does.Contain($"{promoted.PlayerId}, {byPassword.PlayerId}"));

            Assert.That(Admin.Execute("demote", byPassword.PlayerId.ToString()).ok, Is.True);
            Frames(() => !byPassword.IsAdmin);
            Assert.That(promoted.IsAdmin, Is.True);
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(key));
        }

        [Test]
        public void Demote_Of_A_Player_Without_Admin_Leaves_The_Admin_Of_The_Same_Name()
        {
            var admin = Join("Sam");
            var key = Promoted(admin, "Sam").publicKey;
            var stranger = Join("Sam");

            var result = Admin.Execute("demote", stranger.PlayerId.ToString());

            Assert.That(result.ok, Is.False);
            Assert.That(result.message, Does.Contain("is not an admin"));
            Assert.That(game.Session.FindPlayer(admin.PlayerId).isAdmin, Is.True);
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(key));
        }

        // Promoted on two PCs: only the key they are on with goes, and the owner is told of the other.
        [Test]
        public void Demote_Tells_Of_Entries_That_Are_Left()
        {
            var oldKey = new PasswordProof().NewAdminKeys().publicKey;
            setup.admins.Add("Sam", oldKey);
            var client = Join("Sam");
            Promoted(client, "Sam");

            var first = Admin.Execute("demote", "Sam");
            Assert.That(first.ok, Is.True);
            Assert.That(first.message, Does.StartWith("Sam is no longer admin.").And.Contain("1 other entry"));
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(oldKey));

            client.Disconnect();
            Frames(() => game.Session.Players.Count == 0);
            Assert.That(Admin.Execute("demote", "Sam").message, Is.EqualTo("Sam is no longer admin."));
            Assert.That(AdminFile.Load(folder).Admins, Is.Empty);
        }

        [Test]
        public void Demote_That_Can_Not_Be_Written_Still_Holds_For_Now()
        {
            var client = Join();
            Promoted(client, "Client");
            Directory.CreateDirectory(Path.Combine(folder, AdminFile.FileName + ".tmp"));

            var result = Admin.Execute("demote", "Client");
            Frames(() => !client.IsAdmin);

            Assert.That(result.ok, Is.False);
            Assert.That(result.message, Does.Contain("only until the server restarts").And.Contain(AdminFile.FileName));
            Assert.That(AdminFile.Load(folder).Admins, Has.Count.EqualTo(1));
        }

        // The entry is still in the file, but its key must not log them right back in.
        [TestCase(true)]
        [TestCase(false)]
        public void Key_Of_A_Demote_That_Can_Not_Be_Written_Logs_Nobody_In(bool isOn)
        {
            var client = Join();
            var (key, publicKey) = Promoted(client, "Client");
            if (!isOn)
            {
                client.Disconnect();
                Frames(() => game.Session.Players.Count == 0);
            }

            var blocker = Path.Combine(folder, AdminFile.FileName + ".tmp");
            Directory.CreateDirectory(blocker);
            Assert.That(Admin.Execute("demote", "Client").message, Does.Contain("only until the server restarts"));

            client = isOn ? client : Join();
            Frames(() => !client.IsAdmin);
            bool? isTaken = null;
            client.AdminChanged += state => isTaken = state.isKeyLogin ? state.isAdmin : isTaken;
            client.LoginAdminKey(key);
            Frames(() => isTaken != null);
            Assert.That(isTaken, Is.False);
            Assert.That(Admin.KeyGiven(client.PlayerId, publicKey), Is.False);

            // Once the file can be written, a promotion and a demotion work as ever.
            Directory.Delete(blocker);
            var newKey = Promoted(client, "Client").publicKey;
            Assert.That(Admin.Keys.Single(), Is.EqualTo(newKey));
            Assert.That(Admin.Execute("demote", "Client").message, Does.Contain("1 other entry"));
            Assert.That(Admin.Execute("demote", "Client").ok, Is.True);
            Assert.That(AdminFile.Load(folder).Admins, Is.Empty);
        }

        [Test]
        public void Ban_That_Can_Not_Be_Written_Still_Disconnects()
        {
            Join();
            Directory.CreateDirectory(Path.Combine(folder, BanFile.FileName + ".tmp"));

            var result = Admin.Execute("ban", "Client");
            Frames(() => game.Session.Players.Count == 0);

            Assert.That(result.ok, Is.False);
            Assert.That(result.message, Does.StartWith("Disconnected Client").And.Contain("could not be saved"));
            Assert.That(setup.bans.Addresses, Is.Empty);
        }

        [TestCase("kick")]
        [TestCase("ban")]
        [TestCase("promote")]
        public void Name_That_Two_Players_Have_Is_Refused_With_Their_Ids(string command)
        {
            var first = Join("Bob");
            var second = Join("bob");

            var result = Admin.Execute(command, "Bob");

            Assert.That(result.ok, Is.False);
            Assert.That(result.message, Does.Contain($"{first.PlayerId}, {second.PlayerId}"));
            Assert.That(setup.bans.Addresses, Is.Empty);
            Assert.That(setup.admins.Admins, Is.Empty);
        }

        [Test]
        public void Id_Works_Whatever_Others_Are_Called()
        {
            var first = Join("Ann");
            Join(first.PlayerId.ToString());

            Assert.That(Admin.Execute("kick", first.PlayerId.ToString()).message, Is.EqualTo("Kicked Ann."));
        }

        // As a player in the game can send it.
        [TestCase("kick")]
        [TestCase("ban")]
        [TestCase("demote")]
        public void Empty_Name_Is_Nobody(string command)
        {
            Join("");

            Assert.That(Admin.Run(1, command, null).ok, Is.False);
            Assert.That(Admin.Run(1, command, " ").ok, Is.False);
            Assert.That(setup.bans.Addresses, Is.Empty);
        }

        // The file would be refused at the next start.
        [Test]
        public void Player_Without_A_Name_Is_Not_Promoted()
        {
            var client = Join("");

            Assert.That(Admin.Execute("promote", client.PlayerId.ToString()).ok, Is.False);
            Assert.That(setup.admins.Admins, Is.Empty);
        }

        [Test]
        public void Command_In_Capitals_Runs()
        {
            Assert.That(Admin.Execute("PLAYERS", null).message, Is.EqualTo("Nobody is on."));
            Assert.That(Admin.Execute("Mode", "Up").message, Is.EqualTo("Did mode."));
        }

        [Test]
        public void Demote_Of_Nobody_Is_Refused()
        {
            Assert.That(Admin.Execute("demote", "nobody").ok, Is.False);
        }

        [Test]
        public void Game_Commands_Go_To_The_Game()
        {
            Assert.That(Admin.Execute("mode", "Up").message, Is.EqualTo("Did mode."));
            Assert.That(Admin.Execute("fly", null).message, Is.EqualTo("Unknown command 'fly'."));

            Assert.That(game.log, Is.EqualTo(new[] { "pause", "mode Up" }));
        }

        // A player with the admin password kicks another from the game.
        [Test]
        public void In_Game_Admin_Kicks_A_Player()
        {
            var admin = Join("Admin");
            var other = Join("Other");
            admin.LoginAdmin(AdminPassword);
            Frames(() => admin.IsAdmin);

            admin.SendAdminCommand("kick", other.PlayerId.ToString());
            Frames(() => other.State == NetClientState.Disconnected);

            Assert.That(game.Session.Players.Select(player => player.id), Is.EqualTo(new[] { admin.PlayerId }));
        }

        [Test]
        public void Thrown_Command_Keeps_The_Admin_Connected()
        {
            var admin = Join("Admin");
            admin.LoginAdmin(AdminPassword);
            Frames(() => admin.IsAdmin);
            game.onExecute = () => throw new InvalidOperationException("boom");
            string answer = null;
            admin.AdminReplied += (ok, message) => answer = $"{ok} {message}";

            admin.SendAdminCommand("mode", "Up");
            Frames(() => answer != null || admin.State == NetClientState.Disconnected);

            Assert.That(answer, Is.EqualTo("False 'mode' failed: boom"));
            Assert.That(game.Session.Players, Has.Count.EqualTo(1));
            Assert.That(logger.lines.Where(line => line.StartsWith("Error")).ToList(), Has.Count.EqualTo(1).And.Some.Contains("boom"));
        }

        [TestCase("stop", false)]
        [TestCase("status", false)]
        [TestCase("save", true)]
        public void Only_Some_Commands_Run_From_The_Game(string command, bool isAllowed)
        {
            Assert.That(Admin.Run(1, command, null).ok, Is.EqualTo(isAllowed));
        }

        // Promotes the player and gives the key their game made, and the public one, once the server has it.
        private (byte[] privateKey, byte[] publicKey) Promoted(ClientSession client, string name)
        {
            byte[] key = null;
            client.AdminChanged += state => key = state.key ?? key;
            var before = game.Session.AdminKeyOf(client.PlayerId);
            Assert.That(Admin.Execute("promote", name).ok, Is.True);
            Frames(() => key != null && game.Session.AdminKeyOf(client.PlayerId) != before);
            return (key, game.Session.AdminKeyOf(client.PlayerId));
        }

        private ServerAdmin Admin => server.Admin;
    }
}
