using Steamworks;

namespace Artmann.Net.Steam
{
    // One online Steam friend, for lists of friends to invite or join.
    public struct SteamFriend
    {
        public ulong id;
        public string name;

        // Running this game right now.
        public bool isInGame;

        // The Steam ID of the game they host, or 0 when they are not hosting.
        public ulong hostSteamId;

        // Their game asks for a password.
        public bool hasPassword;

        public bool IsHosting => hostSteamId != 0;
    }

    // Where the friends come from: Steam (SteamFriendSource), or made-up ones (MockFriendSource, tests).
    public interface IFriendSource
    {
        bool IsAvailable { get; }

        // Replaces `into` with the friends that are online.
        void Fill(List<SteamFriend> into);

        // Asks the friend to join the game with this connect string (the host's Steam ID).
        bool Invite(ulong friendId, string connect);

        // Tells Steam this player is hosting, so friends see Join Game.
        void PublishHosting(string connect, bool hasPassword);

        void ClearHosting();
    }

    // The real friends list. Steam keeps friends and their rich presence in a local cache,
    // so reading them every couple of seconds is cheap.
    public sealed class SteamFriendSource : IFriendSource
    {
        public const string ConnectKey = "connect";

        // "1" while the hosted game asks for a password.
        private const string LockedKey = "locked";
        private const string Locked = "1";

        private const EFriendFlags Friends = EFriendFlags.k_EFriendFlagImmediate;

        private readonly SteamService _steam;

        public SteamFriendSource(SteamService steam)
        {
            _steam = steam;
        }

        public bool IsAvailable => _steam.IsAvailable;

        public void Fill(List<SteamFriend> into)
        {
            into.Clear();
            if (!_steam.IsAvailable)
            {
                return;
            }

            var appId = SteamUtils.GetAppID().m_AppId;
            var count = SteamFriends.GetFriendCount(Friends);
            for (var i = 0; i < count; i++)
            {
                var id = SteamFriends.GetFriendByIndex(i, Friends);
                if (SteamFriends.GetFriendPersonaState(id) == EPersonaState.k_EPersonaStateOffline)
                {
                    continue;
                }

                into.Add(Read(id, appId));
            }
        }

        public bool Invite(ulong friendId, string connect)
        {
            return _steam.IsAvailable && SteamFriends.InviteUserToGame(new CSteamID(friendId), connect);
        }

        // An empty value removes the key.
        public void PublishHosting(string connect, bool hasPassword)
        {
            if (_steam.IsAvailable)
            {
                SteamFriends.SetRichPresence(ConnectKey, connect);
                SteamFriends.SetRichPresence(LockedKey, hasPassword ? Locked : "");
            }
        }

        public void ClearHosting()
        {
            if (_steam.IsAvailable)
            {
                SteamFriends.ClearRichPresence();
            }
        }

        private static SteamFriend Read(CSteamID id, uint appId)
        {
            var isInGame = SteamFriends.GetFriendGamePlayed(id, out var game) && game.m_gameID.AppID().m_AppId == appId;
            ulong hostSteamId = 0;
            var hasPassword = false;
            if (isInGame)
            {
                SteamIds.TryParse(SteamFriends.GetFriendRichPresence(id, ConnectKey), out hostSteamId);
                hasPassword = SteamFriends.GetFriendRichPresence(id, LockedKey) == Locked;
            }

            return new SteamFriend
            {
                id = id.m_SteamID,
                name = SteamFriends.GetFriendPersonaName(id),
                isInGame = isInGame,
                hostSteamId = hostSteamId,
                hasPassword = hasPassword,
            };
        }
    }

    // Friends hosting first, then running the game, then the rest; by name within each.
    public sealed class FriendOrder : IComparer<SteamFriend>
    {
        public int Compare(SteamFriend a, SteamFriend b)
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
