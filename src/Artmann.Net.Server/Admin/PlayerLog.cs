namespace Artmann.Net.Server
{
    // Logs who joins and leaves, with the address a ban would need.
    public class PlayerLog
    {
        private readonly HostSession _session;
        private readonly ILogger _logger;

        private readonly Dictionary<int, PlayerEntry> _known = new();
        private readonly List<int> _gone = new();

        public PlayerLog(HostSession session, ILogger logger)
        {
            _session = session;
            _logger = logger;
            session.PlayersChanged += Compare;
        }

        private void Compare()
        {
            var count = _session.Players.Count;
            foreach (var player in _session.Players)
            {
                if (!_known.ContainsKey(player.id))
                {
                    var entry = PlayerEntry.Of(player, _session.AddressOf(player.id));
                    _known[player.id] = entry;
                    _logger.Log(LogLevel.Info, $"{entry.name} joined from {entry.address} (player {entry.id}, {count} on)");
                }
            }

            _gone.Clear();
            foreach (var id in _known.Keys)
            {
                if (_session.FindPlayer(id) == null)
                {
                    _gone.Add(id);
                }
            }

            foreach (var id in _gone)
            {
                _logger.Log(LogLevel.Info, $"{_known[id].name} left ({count} on)");
                _known.Remove(id);
            }
        }
    }
}
