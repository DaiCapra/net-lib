namespace Artmann.Net.Server
{
    // What the console completes arguments with. Filled on the main thread; the key reader
    // reads it on its own thread, so each list is swapped whole, never changed in place.
    public class CompletionLists
    {
        private readonly HostSession _session;
        private readonly BanFile _bans;
        private readonly AdminFile _admins;

        private volatile string[] _players = new string[0];
        private volatile string[] _adminNames = new string[0];
        private volatile string[] _bannedAddresses = new string[0];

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
            var players = new List<string>();
            foreach (var player in _session.Players)
            {
                players.Add(player.name);
            }

            var admins = new List<string>();
            foreach (var entry in _admins.Admins)
            {
                admins.Add(entry.name);
            }

            _players = players.ToArray();
            _adminNames = admins.ToArray();
            _bannedAddresses = new List<string>(_bans.Addresses).ToArray();
        }
    }
}
