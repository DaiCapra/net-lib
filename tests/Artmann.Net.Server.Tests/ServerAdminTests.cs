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
            byte[] key = null;
            client.AdminChanged += state => key = state.key;

            Assert.That(Admin.Execute("promote", "Client").ok, Is.True);
            Frames(() => client.IsAdmin);
            Assert.That(AdminFile.Load(folder).Admins.Single().name, Is.EqualTo("Client"));

            client.Disconnect();
            var again = Join();
            again.LoginAdminKey(key);
            Frames(() => again.IsAdmin);
        }

        [Test]
        public void Promoting_Again_Is_One_Write()
        {
            Join();
            Admin.Execute("promote", "Client");
            var oldKey = setup.admins.Keys.Single();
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

            Assert.That(Admin.Execute("promote", "Client").ok, Is.True);

            // Changes are told in order, so after this one every write has been.
            File.WriteAllText(Path.Combine(folder, "end"), "");
            Assert.That(end.Wait(10000), Is.True);
            Assert.That(renames, Is.EqualTo(new[] { AdminFile.FileName }));
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(setup.admins.Keys.Single()).And.Not.EqualTo(oldKey));
        }

        [Test]
        public void Failed_Write_Of_A_Second_Promotion_Keeps_The_First()
        {
            Join();
            Admin.Execute("promote", "Client");
            var key = setup.admins.Keys.Single();

            // A folder where the new file is written first: the write fails, the old file stays.
            Directory.CreateDirectory(Path.Combine(folder, AdminFile.FileName + ".tmp"));
            Assert.That(Admin.Execute("promote", "Client").ok, Is.False);

            Assert.That(setup.admins.Keys.Single(), Is.EqualTo(key));
            Assert.That(AdminFile.Load(folder).Keys.Single(), Is.EqualTo(key));
        }

        [Test]
        public void Demoted_Player_Loses_Admin_Now_And_Later()
        {
            var client = Join();
            byte[] key = null;
            var isKeyRefused = false;
            client.AdminChanged += state =>
            {
                key ??= state.key;
                isKeyRefused |= state.isKeyLogin && !state.isAdmin;
            };
            Admin.Execute("promote", "Client");
            Frames(() => client.IsAdmin);

            Assert.That(Admin.Execute("demote", "Client").ok, Is.True);
            Frames(() => !client.IsAdmin);
            Assert.That(AdminFile.Load(folder).Admins, Is.Empty);

            client.LoginAdminKey(key);
            Frames(() => isKeyRefused);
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

        private ServerAdmin Admin => server.Admin;
    }
}
