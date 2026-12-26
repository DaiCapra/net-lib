namespace Artmann.Net.Server
{
    // Logs who joins and leaves, with the address a ban would need.
    public class PlayerLog
    {
        private readonly HostSession _session;
        private readonly ILogger _logger;

        private readonly Dictionary<int, PlayerEntry> _known = new();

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

            foreach (var entry in _known.Values.Where(entry => _session.FindPlayer(entry.id) == null).ToList())
            {
                _logger.Log(LogLevel.Info, $"{entry.name} left ({count} on)");
                _known.Remove(entry.id);
            }
        }
    }
}
