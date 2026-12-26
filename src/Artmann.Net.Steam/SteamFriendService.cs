namespace Artmann.Net.Steam
{
    // The one place a game asks about friends: who is online, who is hosting, and
    // telling Steam this player is hosting.
    public class SteamFriendService
    {
        private readonly FriendOrder _order = new();

        public SteamFriendService(IFriendSource source)
        {
            Source = source;
        }

        // Can be changed at any time, for made-up friends or a test's.
        public IFriendSource Source { get; set; }

        public bool IsAvailable => Source.IsAvailable;

        // Online friends: hosting first, then running the game, then the rest.
        public void FillOnline(List<SteamFriend> into)
        {
            Source.Fill(into);
            into.Sort(_order);
        }

        public bool Invite(ulong friendId, string connect)
        {
            return Source.Invite(friendId, connect);
        }

        public void PublishHosting(string connect, bool hasPassword)
        {
            Source.PublishHosting(connect, hasPassword);
        }

        public void ClearHosting()
        {
            Source.ClearHosting();
        }

        // Changes when who is listed, or what they show, changes: lists rebuild only then.
        public static int SignatureOf(List<SteamFriend> friends)
        {
            unchecked
            {
                var signature = friends.Count;
                foreach (var friend in friends)
                {
                    signature = signature * 31 + friend.id.GetHashCode();
                    signature = signature * 31 + (friend.name?.GetHashCode() ?? 0);
                    signature = signature * 31 + (friend.isInGame ? 1 : 0);
                    signature = signature * 31 + friend.hostSteamId.GetHashCode();
                    signature = signature * 31 + (friend.hasPassword ? 1 : 0);
                }

                return signature;
            }
        }
    }
}
