namespace Artmann.Net.Server
{
    // What the console completes arguments with. Filled on the main thread; the key reader
    // reads it on its own thread, so each list is swapped whole, never changed in place.
    public class CompletionLists
    {
        private readonly HostSession _session;
        private readonly BanFile _bans;
        private readonly AdminFile _admins;

        private volatile string[] _players = [];
        private volatile string[] _adminNames = [];
        private volatile string[] _bannedAddresses = [];

        public CompletionLists(HostSession session, BanFile bans, AdminFile admins)
        {
            _session = session;
            _bans = bans;
            _admins = admins;
            session.PlayersChanged += Refresh;
        }

        public IReadOnlyList<string> Players => _players;
        public IReadOnlyList<string> Admins => _adminNames;
        public IReadOnlyList<string> Bans => _bannedAddresses;

        // After a join or leave, and after each typed command (a ban, a promotion).
        public void Refresh()
        {
            _players = _session.Players.Select(player => player.name).ToArray();
            _adminNames = _admins.Admins.Select(entry => entry.name).ToArray();
            _bannedAddresses = _bans.Addresses.ToArray();
        }
    }
}
