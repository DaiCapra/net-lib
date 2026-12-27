using System.CommandLine;

namespace Artmann.Net.Server
{
    // The server's command line. It runs the server; the other commands talk to a running one.
    //
    //   var parsing = new ParserConfiguration { ResponseFileTokenReplacer = null };
    //   return new ServerProgram<MyConfig> { id = "mygame", title = "My Game", run = Run }.CommandLine().Parse(args, parsing).Invoke();
    //
    // Without that configuration an argument that starts with '@', like a player's name, is read as a file of arguments.
    public class ServerProgram<TConfig> where TConfig : ServerConfig, new()
    {
        private const int Success = 0;
        private const int Failure = 1;

        private readonly Option<string> _data = new("--data")
        {
            Description = "The server's folder: server.json, bans.json, admins.json, server.key, saves and logs.",
            Recursive = true,
            DefaultValueFactory = _ => Path.Combine(AppContext.BaseDirectory, "data"),
        };

        private readonly Option<bool> _json = new("--json")
        {
            Description = "Print the answer as JSON, for scripts.",
            Recursive = true,
        };

        // See ServerSetup.
        public string id = "";
        public IReadOnlyList<AdminCommand> commands = [];

        // The game's name in the help.
        public string title = "";

        // Opens the game's world, runs a DedicatedServer on the setup (RunInWindow) and gives back what that did. The
        // config is the setup's own, and the server has to run on that one. A ServerConfigException it throws is shown as its message only.
        public Func<ServerSetup, TConfig, bool> run = (_, _) => false;

        // The game can add commands of its own.
        public RootCommand CommandLine()
        {
            var root = new RootCommand($"{title} dedicated server. With no command it runs the server.");
            root.Options.Add(_data);
            root.Options.Add(_json);
            root.SetAction(result => Run(Folder(result)));

            var runCommand = new Command("run", "Runs the server until stopped (Ctrl+C, 'stop', or the service manager).");
            runCommand.SetAction(result => Run(Folder(result)));
            root.Subcommands.Add(runCommand);

            foreach (var command in new AdminCommands(commands).all)
            {
                root.Subcommands.Add(AdminCommandFor(command));
            }

            var config = new Command("config", "The server's config files.");
            var check = new Command("check", "Checks server.json, bans.json, admins.json and server.key without starting.");
            check.SetAction(result => CheckConfig(Folder(result)));
            config.Subcommands.Add(check);
            root.Subcommands.Add(config);
            return root;
        }

        // Sends the command to the running server of the data folder.
        private Command AdminCommandFor(AdminCommand admin)
        {
            var command = new Command(admin.name, admin.description);
            Argument<string>? argument = null;
            if (admin.argument != null)
            {
                argument = new Argument<string>(admin.argument);
                command.Arguments.Add(argument);
            }

            command.SetAction(result =>
            {
                var request = new AdminRequest { command = admin.name, argument = argument == null ? null : result.GetValue(argument) };
                var exitCode = AdminClient.Send(id, Folder(result), request, out var answer);
                var text = result.GetValue(_json) ? JsonFiles.ToText(answer) : answer.message;
                (exitCode == AdminClient.Done ? Console.Out : Console.Error).WriteLine(text);
                return exitCode;
            });
            return command;
        }

        private string Folder(ParseResult result)
        {
            return AdminAddress.FullPathOf(result.GetValue(_data)!);
        }

        private int Run(string folder)
        {
            TConfig? config = null;
            try
            {
                Directory.CreateDirectory(folder);
                using var folderLock = DataFolderLock.Take(folder);

                // One that didn't take the lock: an older version, or a game that runs its server without this class.
                if (AdminClient.IsRunning(id, folder))
                {
                    throw new ServerConfigException($"A server already runs on {folder}.");
                }

                config = LoadConfig(folder);
                var setup = new ServerSetup
                {
                    id = id,
                    commands = commands,
                    folder = folder,
                    config = config,
                    bans = BanFile.Load(folder),
                    admins = AdminFile.Load(folder),
                    key = ServerKeyFile.Load(folder),
                };
                ShowTitle(config);
                return run(setup, config) ? Success : Failure;
            }
            catch (ServerConfigException e)
            {
                Console.Error.WriteLine(e.Message);
                return Failure;
            }
            catch (Exception e)
            {
                // Also from the game's cleanup, after the server ran.
                var what = config?.wasServerUp == true ? "The server stopped on an error" : "Could not start";
                Console.Error.WriteLine($"{what}: {e}");
                return Failure;
            }
        }

        // The window's title, instead of the exe's path.
        private static void ShowTitle(ServerConfig config)
        {
            if (!Console.IsOutputRedirected)
            {
                Console.Title = $"{config.name} (port {config.port})";
            }
        }

        private static int CheckConfig(string folder)
        {
            try
            {
                var bans = BanFile.Load(folder);
                var admins = AdminFile.Load(folder);
                ServerKeyFile.Check(folder);
                if (!File.Exists(Path.Combine(folder, ServerConfigFile.FileName)))
                {
                    Console.WriteLine($"No {ServerConfigFile.FileName} in {folder} yet. The first run writes it with the defaults.");
                    return Success;
                }

                var result = ServerConfigFile.Load<TConfig>(folder);
                Console.WriteLine($"{ServerConfigFile.FileName} is fine. {bans.Addresses.Count} banned addresses, {admins.Admins.Count} promoted admins.");
                if (result.defaulted.Count > 0)
                {
                    Console.WriteLine($"Not in the file, so the default is used: {string.Join(", ", result.defaulted)}");
                }

                return Success;
            }
            catch (ServerConfigException e)
            {
                Console.Error.WriteLine(e.Message);
                return Failure;
            }
        }

        private static TConfig LoadConfig(string folder)
        {
            var result = ServerConfigFile.Load<TConfig>(folder);
            var path = Path.Combine(folder, ServerConfigFile.FileName);
            if (result.isNew)
            {
                Console.WriteLine($"Wrote {path} with the defaults.");
            }

            if (result.defaulted.Count > 0)
            {
                Console.WriteLine($"Not in {path}, so the default is used: {string.Join(", ", result.defaulted)}");
            }

            return result.config;
        }
    }
}
