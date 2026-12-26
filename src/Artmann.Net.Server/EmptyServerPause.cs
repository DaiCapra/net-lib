namespace Artmann.Net.Server
{
    // Nobody joined: the world waits. The last player leaving saves first, so nothing is lost
    // if the machine goes down while the server is empty.
    public class EmptyServerPause
    {
        private readonly IServerGame _game;
        private readonly ServerConfig _config;
        private readonly ILogger _logger;

        private bool _isStarted;
        private bool _isPausedByUs;

        // Someone played since the last pause, so there is something to save.
        private bool _hasPlayed;

        public EmptyServerPause(IServerGame game, ServerConfig config, ILogger logger)
        {
            _game = game;
            _config = config;
            _logger = logger;
            game.Session.PlayersChanged += Check;
        }

        // Once the server listens.
        public void Start()
        {
            _isStarted = true;
            Check();
        }

        private void Check()
        {
            if (!_isStarted || !_config.pauseWhenEmpty)
            {
                return;
            }

            var isEmpty = _game.Session.Players.Count == 0;
            if (isEmpty && !_isPausedByUs)
            {
                _isPausedByUs = true;
                _game.Pause(_hasPlayed);
                _hasPlayed = false;
                _logger.Log(LogLevel.Info, "Nobody is on: the world is paused.");
            }
            else if (!isEmpty)
            {
                _hasPlayed = true;
                if (_isPausedByUs)
                {
                    _isPausedByUs = false;
                    _game.Resume();
                    _logger.Log(LogLevel.Info, "A player joined: the world runs again.");
                }
            }
        }
    }
}
