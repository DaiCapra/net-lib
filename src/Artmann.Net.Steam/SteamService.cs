using Steamworks;

namespace Artmann.Net.Steam
{
    // Starts the Steam API when the Steam client is running, and keeps it ticking. Without
    // Steam (or without an app id) it stays unavailable. Whoever makes one calls Start,
    // RunCallbacks every frame, and Shutdown.
    public class SteamService
    {
        // The variable Steam reads the app id from when it starts a game itself.
        private const string AppIdVariable = "SteamAppId";
        private const string AppIdFile = "steam_appid.txt";

        private readonly ILogger? _logger;

        // Held so Steam keeps calling it.
        private Callback<GameRichPresenceJoinRequested_t>? _joinRequested;

        public SteamService(ILogger? logger = null)
        {
            _logger = logger;
        }

        // Shutdown ran, Steam up or not.
        public bool IsShutDown { get; private set; }

        public bool IsAvailable { get; private set; }

        // This player's Steam ID. 0 when Steam is not available.
        public ulong SteamId { get; private set; }

        // This player's Steam name. Empty when Steam is not available.
        public string PersonaName => IsAvailable ? SteamFriends.GetPersonaName() : "";

        // A friend accepted an invite, or picked Join Game in Steam. The value is the host's Steam ID.
        public event Action<ulong>? JoinRequested;

        // Steam hands out its messages here, so call it every frame.
        public void RunCallbacks()
        {
            if (IsAvailable)
            {
                SteamAPI.RunCallbacks();
            }
        }

        public void Shutdown()
        {
            IsShutDown = true;
            if (!IsAvailable)
            {
                return;
            }

            IsAvailable = false;
            SteamId = 0;
            _joinRequested?.Dispose();
            _joinRequested = null;
            SteamAPI.Shutdown();
        }

        public void Start()
        {
            if (IsAvailable)
            {
                return;
            }

            try
            {
                UseAppIdBesideExe();

                // Init takes ~60 ms to fail when Steam is closed; this check takes 0.2 ms.
                IsAvailable = SteamAPI.IsSteamRunning() && SteamAPI.Init();
            }
            catch (Exception exception)
            {
                // No steam_api64.dll for this platform, or not allowed to load it.
                _logger?.Log(LogLevel.Warn, $"Steam is not available: {exception.Message}");
                return;
            }

            if (!IsAvailable)
            {
                _logger?.Log(LogLevel.Warn, "Steam is not running, or it refused to start this app.");
                return;
            }

            SteamId = SteamUser.GetSteamID().m_SteamID;
            SteamNetworkingUtils.InitRelayNetworkAccess();
            _joinRequested = Callback<GameRichPresenceJoinRequested_t>.Create(OnJoinRequested);
        }

        // Steam looks for steam_appid.txt in the working directory only. This reads the one beside the exe,
        // wherever it was started from. Without the file nothing changes.
        private static void UseAppIdBesideExe()
        {
            var path = Path.Combine(AppContext.BaseDirectory, AppIdFile);
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AppIdVariable)) || !File.Exists(path))
            {
                return;
            }

            var appId = File.ReadAllText(path).Trim();
            if (uint.TryParse(appId, out _))
            {
                Environment.SetEnvironmentVariable(AppIdVariable, appId);
            }
        }

        // A friend accepted an invite, or picked Join Game, while this game runs.
        private void OnJoinRequested(GameRichPresenceJoinRequested_t request)
        {
            if (SteamIds.TryParse(request.m_rgchConnect, out var hostSteamId))
            {
                RequestJoin(hostSteamId);
            }
        }

        // Raises JoinRequested. Public so tests without a Steam client can ask to join too.
        public void RequestJoin(ulong hostSteamId)
        {
            JoinRequested?.Invoke(hostSteamId);
        }
    }
}
