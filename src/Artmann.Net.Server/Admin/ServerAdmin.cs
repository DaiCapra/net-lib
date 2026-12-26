using System.Diagnostics;
using System.Text;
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

        private readonly PasswordProof _passwordProof = new();
        // The key each player on now was promoted with this run, so demote removes theirs only.
        private readonly Dictionary<int, byte[]> _promotedKeys = new();
        private readonly Stopwatch _uptime = Stopwatch.StartNew();

        // The port is asked for on each 'status': the server listens later.
        public ServerAdmin(IServerGame game, ServerSetup setup, ServerLoop loop, Func<int> port)
        {
            _game = game;
            _session = game.Session;
            _setup = setup;
            _loop = loop;
            _port = port;
            Commands = new AdminCommands(setup.commands);
        }

        public AdminCommands Commands { get; }

        public IReadOnlyList<byte[]> Keys => _setup.admins.Keys;

        public AdminResult Execute(string command, string? argument)
        {
            return command switch
            {
                "status" => Status(),
                "players" => Players(),
                "kick" => Kick(argument ?? ""),
                "ban" => Ban(argument ?? ""),
                "unban" => Unban(argument ?? ""),
                "promote" => Promote(argument ?? ""),
                "demote" => Demote(argument ?? ""),
                "admins" => Admins(),
                AdminCommands.Stop => Stop(),
                _ => ExecuteInGame(command, argument),
            };
        }

        private AdminResult ExecuteInGame(string command, string? argument)
        {
            return Commands.Find(command) != null
                ? _game.Execute(command, argument)
                : AdminResult.Refused($"Unknown command '{command}'.");
        }

        // A logged-in player in the game. Pausing needs no admin.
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
            var players = new List<PlayerEntry>();
            var text = new StringBuilder();
            foreach (var player in _session.Players)
            {
                var entry = PlayerEntry.Of(player, _session.AddressOf(player.id));
                players.Add(entry);
                text.AppendLine($"{entry.id} {entry.name} ({entry.address})");
            }

            return AdminResult.Done(players.Count == 0 ? "Nobody is on." : text.ToString().TrimEnd(), players);
        }

        private AdminResult Kick(string who)
        {
            var player = Find(who);
            if (player == null)
            {
                return NoSuchPlayer(who);
            }

            _session.Kick(player.id);
            return AdminResult.Done($"Kicked {player.name}.");
        }

        private AdminResult Ban(string who)
        {
            var player = Find(who);
            if (player == null)
            {
                return NoSuchPlayer(who);
            }

            var address = _session.AddressOf(player.id);
            try
            {
                _session.Ban(player.id);
            }
            catch (Exception e) when (IsFileError(e))
            {
                return FileRefused("ban", e);
            }

            return AdminResult.Done($"Banned {player.name} ({address}).");
        }

        private AdminResult Unban(string address)
        {
            try
            {
                return _setup.bans.Unban(address) ? AdminResult.Done($"Unbanned {address}.") : AdminResult.Refused($"{address} is not banned.");
            }
            catch (Exception e) when (IsFileError(e))
            {
                return FileRefused("unban", e);
            }
        }

        private AdminResult Promote(string who)
        {
            var player = Find(who);
            if (player == null)
            {
                return NoSuchPlayer(who);
            }

            var key = _passwordProof.NewAdminKey();
            try
            {
                // The old key goes with the new one's write: a failure keeps the old entry.
                if (_promotedKeys.TryGetValue(player.id, out var oldKey))
                {
                    _setup.admins.RemoveKey(oldKey);
                }

                _setup.admins.Add(player.name, key);
            }
            catch (Exception e) when (IsFileError(e))
            {
                return FileRefused("promote", e);
            }

            _promotedKeys[player.id] = key;
            _session.GrantAdmin(player.id, key);
            return AdminResult.Done($"{player.name} is admin, on later joins too.");
        }

        // By a promoted name, or a player on now (also one who logged in with the password).
        // A player on now loses only their own key and admin; names aren't unique.
        private AdminResult Demote(string who)
        {
            try
            {
                return DemoteNow(who);
            }
            catch (Exception e) when (IsFileError(e))
            {
                return FileRefused("demote", e);
            }
        }

        private AdminResult DemoteNow(string who)
        {
            var player = Find(who);
            var name = player?.name ?? who;
            var removed = 0;
            var revoked = false;
            if (player != null)
            {
                if (_promotedKeys.TryGetValue(player.id, out var key) && _setup.admins.RemoveKey(key))
                {
                    _promotedKeys.Remove(player.id);
                    removed++;
                }
                else
                {
                    // Promoted in an earlier session: only the name tells which entry.
                    removed += _setup.admins.Remove(name);
                }

                if (player.isAdmin)
                {
                    _session.RevokeAdmin(player.id);
                    revoked = true;
                }
            }
            else
            {
                removed += _setup.admins.Remove(name);
                foreach (var other in _session.Players)
                {
                    if (other.isAdmin && string.Equals(other.name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        _session.RevokeAdmin(other.id);
                        revoked = true;
                    }
                }
            }

            return removed > 0 || revoked
                ? AdminResult.Done($"{name} is no longer admin.")
                : AdminResult.Refused($"'{who}' is not an admin. 'admins' lists them.");
        }

        private AdminResult Admins()
        {
            var names = new List<string>();
            foreach (var entry in _setup.admins.Admins)
            {
                names.Add(entry.name);
            }

            return AdminResult.Done(names.Count == 0 ? "Nobody is promoted." : string.Join(", ", names), names);
        }

        // The world is saved as the server stops.
        private AdminResult Stop()
        {
            _loop.Stop();
            return AdminResult.Done("Stopping.");
        }

        // By id, or by name when no id matches.
        private NetPlayer Find(string who)
        {
            var player = int.TryParse(who, out var id) ? _session.FindPlayer(id) : null;
            if (player != null)
            {
                return player;
            }

            foreach (var other in _session.Players)
            {
                if (string.Equals(other.name, who, StringComparison.OrdinalIgnoreCase))
                {
                    return other;
                }
            }

            return null;
        }

        private static bool IsFileError(Exception e)
        {
            return e is IOException or UnauthorizedAccessException;
        }

        // The file write failed and the change was rolled back.
        private static AdminResult FileRefused(string command, Exception e)
        {
            return AdminResult.Refused($"Could not {command}: the file can't be written ({e.Message}).");
        }

        private static AdminResult NoSuchPlayer(string who)
        {
            return AdminResult.Refused($"No player '{who}'. 'players' lists who is on.");
        }
    }
}
