namespace Artmann.Net.Steam.Tests
{
    public class SteamTests
    {
        [Test]
        public void Steam_Dlls_Come_With_The_Project()
        {
            var folder = AppContext.BaseDirectory;

            Assert.That(Path.Combine(folder, "Steamworks.NET.dll"), Does.Exist);
            Assert.That(Path.Combine(folder, "steam_api64.dll"), Does.Exist);
        }

        [TestCase("76561198000000101", 76561198000000101UL)]
        [TestCase(" 76561198000000101 ", 76561198000000101UL)]
        public void Steam_Ids_Read_A_Player(string text, ulong expected)
        {
            Assert.That(SteamIds.TryParse(text, out var steamId), Is.True);
            Assert.That(steamId, Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("127.0.0.1")]
        [TestCase("12345")]
        [TestCase("76561197960265728")] // A player's base with account 0.
        public void Steam_Ids_Refuse_Anything_Else(string? text)
        {
            Assert.That(SteamIds.TryParse(text!, out var steamId), Is.False);
            Assert.That(steamId, Is.EqualTo(0UL));
        }

        // 1000 is the first of Steam's end reasons that are an app's own; 5003 is Steam's, for a remote timeout.
        [TestCase(1006, NetDisconnectReason.OutOfSync)]
        [TestCase(1000, NetDisconnectReason.Unknown)]
        [TestCase(1200, NetDisconnectReason.Unknown)]
        [TestCase(5003, NetDisconnectReason.Unknown)]
        [TestCase(0, NetDisconnectReason.Unknown)]
        public void Link_Closed_By_The_Far_End_Has_Its_Reason(int endReason, NetDisconnectReason expected)
        {
            var link = new SteamLink(default, 76561198000000101, 1024);

            link.MarkDisconnected(endReason);

            Assert.That(link.IsConnected, Is.False);
            Assert.That(link.RemoteCloseReason, Is.EqualTo(expected));
        }

        // What Steam says of a link that is already closed is not why it closed.
        [Test]
        public void Link_Already_Closed_Keeps_Its_Reason()
        {
            var link = new SteamLink(default, 76561198000000101, 1024);
            link.MarkDisconnected(0);

            link.MarkDisconnected(1006);

            Assert.That(link.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Unknown));
        }

        [Test]
        public void Join_Request_Gives_The_Hosts_Steam_Id()
        {
            var steam = new SteamService();
            var hosts = new List<ulong>();
            steam.JoinRequested += hosts.Add;

            steam.RequestJoin(76561198000000101);

            Assert.That(hosts, Is.EqualTo(new[] { 76561198000000101UL }));
        }

        [Test]
        public void Online_Friends_List_Hosts_Then_Players_Then_The_Rest_By_Name()
        {
            var service = new SteamFriendService(new MockFriendSource(new NoFriends()));
            var friends = new List<SteamFriend>();

            service.FillOnline(friends);

            Assert.That(friends.ConvertAll(f => f.name), Is.EqualTo(new[] { "Anna", "Bob", "Carl", "A Friend With A Very Long Steam Name", "Dana" }));
            Assert.That(service.IsAvailable, Is.True);
        }

        [Test]
        public void Friend_Signature_Changes_When_A_Friend_Starts_Hosting()
        {
            var friends = new List<SteamFriend> { new() { id = 1, name = "Anna", isInGame = true } };
            var before = SteamFriendService.SignatureOf(friends);

            friends[0] = friends[0] with { hostSteamId = 76561198000000101 };

            Assert.That(SteamFriendService.SignatureOf(friends), Is.Not.EqualTo(before));
        }

        [Test]
        public void Mock_Friends_Pass_Hosting_On_To_Steam()
        {
            var steam = new NoFriends();
            var mock = new MockFriendSource(steam);

            mock.PublishHosting("76561198000000101", hasPassword: true);
            mock.ClearHosting();

            Assert.That(steam.Calls, Is.EqualTo(new[] { "publish 76561198000000101 True", "clear" }));
        }

        private sealed class NoFriends : IFriendSource
        {
            public readonly List<string> Calls = new();

            public bool IsAvailable => false;

            public void Fill(List<SteamFriend> into)
            {
                into.Clear();
            }

            public bool Invite(ulong friendId, string connect) => false;

            public void PublishHosting(string connect, bool hasPassword)
            {
                Calls.Add($"publish {connect} {hasPassword}");
            }

            public void ClearHosting()
            {
                Calls.Add("clear");
            }
        }
    }
}
