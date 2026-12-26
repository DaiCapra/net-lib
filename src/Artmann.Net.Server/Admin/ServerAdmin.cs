using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Artmann.Net.Server
{
    // The owner's commands (AdminCommands). The console, the CLI and the in-game admin all
    // run them here, on the main thread.
    public class ServerAdmin : INetAdmin
    {
        private const int BytesPerMegabyte = 1024 * 1024;

        private readonly IServerGame _game;
        private readonly HostSession _session;
        private readonly ServerSetup _setup;
        private readonly ServerLoop _loop;
        private readonly Func<int> _port;
        private readonly ILogger _logger;

        private readonly PasswordProof _passwordProof = new();
        // The key each player on now was promoted with this run, so demote removes theirs only.
        private readonly Dictionary<int, byte[]> _promotedKeys = new();
        private readonly Stopwatch _uptime = Stopwatch.StartNew();

        // The port is asked for on each 'status': the server listens later.
        public ServerAdmin(IServerGame game, ServerSetup setup, ServerLoop loop, Func<int> port, ILogger logger)
        {
            _game = game;
            _session = game.Session;
            _setup = setup;
            _loop = loop;
            _port = port;
            _logger = logger;
            Commands = new AdminCommands(setup.commands);
        }

        public AdminCommands Commands { get; }

        public IReadOnlyList<byte[]> Keys => _setup.admins.Keys;

        public bool IsStopping => _loop.IsStopping;

        // A command that throws is refused: whoever sent it hears why, and the server runs on.
        public AdminResult Execute(string command, string? argument)
        {
            // What a command changed now would not be in the save.
            if (IsStopping && command != AdminCommands.Stop)
            {
                return AdminResult.Refused("The server is stopping.");
            }

            try
            {
                var result = Dispatch(command, argument);
                if (result.end != null)
                {
                    result.end = EndOf(command, result.end);
                }

                return result;
            }
            catch (Exception e)
            {
                return Failed(command, e);
            }
        }

        private async Task<AdminResult> EndOf(string command, Task<AdminResult> end)
        {
            try
            {
                return await end;
            }
            catch (Exception e)
            {
                return Failed(command, e);
            }
        }

        private AdminResult Failed(string command, Exception e)
        {
            _logger.Log(LogLevel.Error, $"The command '{command}' failed: {e}");
            return AdminResult.Refused($"'{command}' failed: {e.Message}");
        }

        private AdminResult Dispatch(string command, string? argument)
        {
            var who = argument ?? "";
            return command switch
            {
                "status" => Status(),
                "players" => Players(),
                "kick" => OnPlayer(who, Kick),
                "ban" => ChangeFile(command, () => OnPlayer(who, Ban)),
                "unban" => ChangeFile(command, () => Unban(who)),
                "promote" => ChangeFile(command, () => OnPlayer(who, Promote)),
                "demote" => ChangeFile(command, () => Demote(who)),
                "admins" => Admins(),
                AdminCommands.Stop => Stop(),
                _ => Commands.Find(command) != null ? _game.Execute(command, argument) : AdminResult.Refused($"Unknown command '{command}'."),
            };
        }

        // A logged-in player in the game.
        public NetAdminReply Run(int playerId, string command, string argument)
        {
            var isAllowed = Commands.Find(command)?.isInGame == true;
            var result = isAllowed ? Execute(command, argument) : AdminResult.Refused($"'{command}' can't be done from the game.");
            return new NetAdminReply { ok = result.ok, message = result.message };
        }

        private AdminResult Status()
        {
            var config = _setup.config;
            var world = _game.Status();
            var uptimeSeconds = (long)_uptime.Elapsed.TotalSeconds;
            var memoryMegabytes = Environment.WorkingSet / BytesPerMegabyte;
            var status = new JsonObject { ["name"] = config.name };
            foreach (var (key, value) in world.details)
            {
                status[key] = value?.DeepClone();
            }

            status["players"] = _session.Players.Count;
            status["maxPlayers"] = config.maxPlayers;
            status["port"] = _port();
            status["uptimeSeconds"] = uptimeSeconds;
            status["memoryMegabytes"] = memoryMegabytes;
            var text = $"{config.name}: {world.text}, {_session.Players.Count}/{config.maxPlayers} players, port {_port()}, " +
                       $"up {TimeSpan.FromSeconds(uptimeSeconds)}, {memoryMegabytes} MB";
            return AdminResult.Done(text, status);
        }

        private AdminResult Players()
        {
            var players = _session.Players.Select(player => PlayerEntry.Of(player, _session.AddressOf(player.id))).ToList();
            var lines = players.Select(entry => $"{entry.id} {entry.name} ({entry.address})");
            return AdminResult.Done(players.Count == 0 ? "Nobody is on." : string.Join(Environment.NewLine, lines), players);
        }

        private AdminResult Kick(NetPlayer player)
        {
            _session.Kick(player.id);
            return AdminResult.Done($"Kicked {player.name}.");
        }

        private AdminResult Ban(NetPlayer player)
        {
            var address = _session.AddressOf(player.id);
            _session.Ban(player.id);
            return AdminResult.Done($"Banned {player.name} ({address}).");
        }

        private AdminResult Unban(string address)
        {
            return _setup.bans.Unban(address) ? AdminResult.Done($"Unbanned {address}.") : AdminResult.Refused($"{address} is not banned.");
        }

        private AdminResult Promote(NetPlayer player)
        {
            var key = _passwordProof.NewAdminKey();
            if (_promotedKeys.TryGetValue(player.id, out var oldKey))
            {
                _setup.admins.Replace(oldKey, player.name, key);
            }
            else
            {
                _setup.admins.Add(player.name, key);
            }

            _promotedKeys[player.id] = key;
            _session.GrantAdmin(player.id, key);
            return AdminResult.Done($"{player.name} is admin, on later joins too.");
        }

        // By a promoted name, or a player on now (also one who logged in with the password).
        // A player on now loses only their own key and admin; names aren't unique.
        private AdminResult Demote(string who)
        {
            var player = Find(who);
            var name = player?.name ?? who;
            bool isDemoted;
            if (player != null && _promotedKeys.TryGetValue(player.id, out var key) && _setup.admins.RemoveKey(key))
            {
                _promotedKeys.Remove(player.id);
                isDemoted = true;
            }
            else
            {
                // Not on, or promoted in an earlier session: only the name tells which entry.
                isDemoted = _setup.admins.Remove(name);
            }

            if (player?.isAdmin == true)
            {
                _session.RevokeAdmin(player.id);
                isDemoted = true;
            }

            return isDemoted
                ? AdminResult.Done($"{name} is no longer admin.")
                : AdminResult.Refused($"'{who}' is not an admin. 'admins' lists them.");
        }

        private AdminResult Admins()
        {
            var names = _setup.admins.Admins.Select(entry => entry.name).ToList();
            return AdminResult.Done(names.Count == 0 ? "Nobody is promoted." : string.Join(", ", names), names);
        }

        // The world is saved as the server stops.
        private AdminResult Stop()
        {
            _loop.Stop();
            return AdminResult.Done("Stopping.");
        }

        private AdminResult OnPlayer(string who, Func<NetPlayer, AdminResult> run)
        {
            var player = Find(who);
            return player != null ? run(player) : AdminResult.Refused($"No player '{who}'. 'players' lists who is on.");
        }

        // By id, or by name when no id matches.
        private NetPlayer? Find(string who)
        {
            var player = int.TryParse(who, out var id) ? _session.FindPlayer(id) : null;
            return player ?? _session.Players.FirstOrDefault(other => string.Equals(other.name, who, StringComparison.OrdinalIgnoreCase));
        }

        // For the commands that write bans.json or admins.json. A write that failed was rolled back.
        private static AdminResult ChangeFile(string command, Func<AdminResult> run)
        {
            try
            {
                return run();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return AdminResult.Refused($"Could not {command}: the file can't be written ({e.Message}).");
            }
        }
    }
}
