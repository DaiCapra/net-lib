namespace Artmann.Net.Server
{
    public class AdminCommand
    {
        public string name = "";
        public string description = "";

        // What its one argument is called; null when it takes none. Tab completes a "player", a "name" (a promoted
        // player's) and an "address" (a banned one).
        public string? argument;

        // The words the argument can be, for Tab, when they are always the same.
        public IReadOnlyList<string> choices = [];

        // A logged-in player may run it from the game.
        public bool isInGame;
    }

    // Every admin command, for the console, the CLI's help and the in-game admin.
    // ServerAdmin.Execute runs them.
    public class AdminCommands
    {
        public const string Stop = "stop";

        public readonly List<AdminCommand> all = new()
        {
            new AdminCommand { name = "status", description = "World, players, uptime and memory." },
            new AdminCommand { name = "players", description = "Who is on, with id and address." },
            new AdminCommand { name = "kick", description = "Removes a player.", argument = "player", isInGame = true },
            new AdminCommand { name = "ban", description = "Removes a player and keeps their address out.", argument = "player", isInGame = true },
            new AdminCommand { name = "unban", description = "Lets an address join again.", argument = "address" },
            new AdminCommand { name = "promote", description = "Makes a player admin, on later joins too.", argument = "player", isInGame = true },
            new AdminCommand { name = "demote", description = "Takes admin away, now and on later joins.", argument = "name", isInGame = true },
            new AdminCommand { name = "admins", description = "Lists the promoted players." },
        };

        public AdminCommands(IEnumerable<AdminCommand> gameCommands)
        {
            all.AddRange(gameCommands);
            all.Add(new AdminCommand { name = Stop, description = "Saves and stops the server." });
        }

        public AdminCommand? Find(string name)
        {
            foreach (var command in all)
            {
                if (command.name == name)
                {
                    return command;
                }
            }

            return null;
        }
    }
}
