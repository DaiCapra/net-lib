namespace Artmann.Net.Steam
{
    // Made-up Steam friends for development, so a game's friends lists can be tried without
    // anyone online: friends hosting with and without a password, one in game, two only online.
    // Invites go nowhere. Hosting presence still goes to the source it wraps, so a real friend
    // can join.
    public sealed class MockFriendSource : IFriendSource
    {
        private readonly IFriendSource _steam;
        private readonly List<SteamFriend> _friends = new()
        {
            new SteamFriend { id = 76561198000000101, name = "Anna", isInGame = true, hostSteamId = 76561198000000101 },
            new SteamFriend { id = 76561198000000102, name = "Bob", isInGame = true, hostSteamId = 76561198000000102, hasPassword = true },
            new SteamFriend { id = 76561198000000103, name = "Carl", isInGame = true },
            new SteamFriend { id = 76561198000000104, name = "Dana" },
            new SteamFriend { id = 76561198000000105, name = "A Friend With A Very Long Steam Name" },
        };

        public MockFriendSource(IFriendSource steam)
        {
            _steam = steam;
        }

        public bool IsAvailable => true;

        public void Fill(List<SteamFriend> into)
        {
            into.Clear();
            into.AddRange(_friends);
        }

        public bool Invite(ulong friendId, string connect) => true;

        public void PublishHosting(string connect, bool hasPassword)
        {
            _steam.PublishHosting(connect, hasPassword);
        }

        public void ClearHosting()
        {
            _steam.ClearHosting();
        }
    }
}
