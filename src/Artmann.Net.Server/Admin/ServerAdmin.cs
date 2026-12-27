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

        // Demoted, but still in admins.json, which couldn't be written: they log nobody in until the server restarts.
        private readonly List<byte[]> _revokedKeys = new();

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

        public IReadOnlyList<byte[]> Keys => _setup.admins.Keys.Where(key => !IsRevoked(key)).ToList();

        public bool IsStopping => _loop.IsStopping;

        // A command that throws is refused: whoever sent it hears why, and the server runs on.
        public AdminResult Execute(string command, string? argument)
        {
            // As it is listed, whatever the case it was typed in.
            command = Commands.Find(command)?.name ?? command;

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
                "ban" => OnPlayer(who, Ban),
                "unban" => ChangeFile(command, () => Unban(who)),
                "promote" => OnPlayer(who, Promote),
                "demote" => Demote(who),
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
            try
            {
                _session.Ban(player.id);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The owner wants them gone now, saved or not. Does nothing to a link the session closed already.
                _session.Kick(player.id);
                return AdminResult.Refused($"Disconnected {player.name} ({address}), but they can join again: the ban could not be saved, "
                    + $"{BanFile.FileName} can't be written ({e.Message}).");
            }

            return AdminResult.Done($"Banned {player.name} ({address}).");
        }

        private AdminResult Unban(string address)
        {
            return _setup.bans.Unban(address) ? AdminResult.Done($"Unbanned {address}.") : AdminResult.Refused($"{address} is not banned.");
        }

        private AdminResult Promote(NetPlayer player)
        {
            // admins.json lists them by name, and demote finds them by it later.
            if (string.IsNullOrWhiteSpace(player.name))
            {
                return AdminResult.Refused($"Player {player.id} has no name, so they can't be promoted.");
            }

            _session.GrantAdmin(player.id);
            return AdminResult.Done($"{player.name} is admin, on later joins too.");
        }

        // The game of the player just promoted made its key. One key for each player: an older one, also from an earlier
        // join, goes. Called while the session reads the player's frame, where an exception would close their link.
        public bool KeyGiven(int playerId, byte[] publicKey)
        {
            // The game can promote a player without a name, and the file would be refused at the next start.
            var name = _session.FindPlayer(playerId)?.name;
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            // It would not log them in. A game makes a new key for each promotion, so only a changed one sends this.
            if (IsRevoked(publicKey))
            {
                return false;
            }

            try
            {
                _setup.admins.Replace(_session.AdminKeyOf(playerId) ?? publicKey, name, publicKey);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _logger.Log(LogLevel.Error, $"{name} is admin only until they leave: {AdminFile.FileName} can't be written ({e.Message}).");
                return false;
            }
        }

        // A player on now, or a promoted name. The first loses their own key only: names aren't unique. Whoever is on
        // with a key that goes loses admin too, whatever they are called now.
        private AdminResult Demote(string who)
        {
            if (string.IsNullOrWhiteSpace(who))
            {
                return NobodyNamed();
            }

            var players = Find(who);
            if (players.Count > 1)
            {
                // The others called the same have nothing to lose. With no admin among them it is the promoted name.
                players = players.Where(player => player.isAdmin).ToList();
            }

            if (players.Count > 1)
            {
                return Ambiguous(who, players);
            }

            var player = players.FirstOrDefault();
            var name = player?.name ?? who;
            var keys = KeysToRemove(player, name);
            var isRemoved = false;
            Exception? failure = null;
            try
            {
                isRemoved = _setup.admins.RemoveKeys(keys);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Whoever is on still loses it now, and can't log in with the key again.
                failure = e;
                _revokedKeys.AddRange(keys.Where(key => !IsRevoked(key)));
            }

            var admins = _session.Players.Where(other => other.isAdmin && (other == player || keys.Any(key => IsKeyOf(other, key)))).ToList();
            foreach (var admin in admins)
            {
                _session.RevokeAdmin(admin.id);
            }

            if (failure != null)
            {
                return AdminResult.Refused($"{name} is no longer admin, but only until the server restarts: {AdminFile.FileName} can't be written ({failure.Message}).");
            }

            return isRemoved || admins.Count > 0
                ? AdminResult.Done($"{name} is no longer admin.{EntriesLeft(name)}")
                : AdminResult.Refused($"'{who}' is not an admin. 'admins' lists them.");
        }

        // Another player's, or this one's from an earlier promotion, on another PC: with that key they are admin again.
        private string EntriesLeft(string name)
        {
            var count = _setup.admins.KeysOf(name).Count;
            if (count == 0)
            {
                return "";
            }

            var entries = count == 1 ? "1 other entry" : $"{count} other entries";
            return $" {AdminFile.FileName} still has {entries} with that name, theirs or another player's. "
                + $"To remove {(count == 1 ? "it" : "them")} too, demote '{name}' again while nobody of that name is on.";
        }

        private List<byte[]> KeysToRemove(NetPlayer? player, string name)
        {
            if (player != null && _session.AdminKeyOf(player.id) is { } own)
            {
                return [own];
            }

            // Not on, or on without a key: only the name tells which entry. A player who is on leaves the entries that
            // others are on with.
            var keys = _setup.admins.KeysOf(name);
            if (player != null)
            {
                keys.RemoveAll(key => _session.Players.Any(other => IsKeyOf(other, key)));
            }

            return keys;
        }

        private bool IsKeyOf(NetPlayer player, byte[] key)
        {
            return _session.AdminKeyOf(player.id)?.AsSpan().SequenceEqual(key) == true;
        }

        private bool IsRevoked(byte[] key)
        {
            return _revokedKeys.Any(revoked => revoked.AsSpan().SequenceEqual(key));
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
            if (string.IsNullOrWhiteSpace(who))
            {
                return NobodyNamed();
            }

            var players = Find(who);
            return players.Count switch
            {
                0 => AdminResult.Refused($"No player '{who}'. 'players' lists who is on."),
                1 => run(players[0]),
                _ => Ambiguous(who, players),
            };
        }

        // By id, or by name when no id matches: an id always works, whatever others call themselves.
        private List<NetPlayer> Find(string who)
        {
            var player = int.TryParse(who, out var id) ? _session.FindPlayer(id) : null;
            return player != null
                ? [player]
                : _session.Players.Where(other => string.Equals(other.name, who, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private static AdminResult NobodyNamed()
        {
            return AdminResult.Refused("Say which player, by name or id.");
        }

        private static AdminResult Ambiguous(string who, List<NetPlayer> players)
        {
            return AdminResult.Refused($"{players.Count} players are called '{who}'. Use an id: {string.Join(", ", players.Select(player => player.id))}.");
        }

        // A write that failed was rolled back.
        private static AdminResult ChangeFile(string command, Func<AdminResult> run)
        {
            try
            {
                return run();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return NotWritten(command, e);
            }
        }

        private static AdminResult NotWritten(string command, Exception e)
        {
            return AdminResult.Refused($"Could not {command}: the file can't be written ({e.Message}).");
        }
    }
}
