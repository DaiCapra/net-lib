namespace Artmann.Net.Steam
{
    // The one place a game asks about friends: who is online, who is hosting, and
    // telling Steam this player is hosting.
    public class SteamFriendService
    {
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
            into.Sort(Compare);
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
            var signature = new HashCode();
            foreach (var friend in friends)
            {
                signature.Add(friend);
            }

            return signature.ToHashCode();
        }

        private static int Compare(SteamFriend a, SteamFriend b)
        {
            if (a.IsHosting != b.IsHosting)
            {
                return a.IsHosting ? -1 : 1;
            }

            if (a.isInGame != b.isInGame)
            {
                return a.isInGame ? -1 : 1;
            }

            return string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
