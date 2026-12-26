namespace Artmann.Net.Server
{
    // Commands typed into the server's window. Lines are read on their own thread and run on
    // the main thread. In a window, keys are read one by one (Tab completes, Up and Down go
    // through history); without one (a service, Docker) stdin is read by line, or is closed.
    public class ServerConsole
    {
        private readonly IServerGame _game;
        private readonly ServerAdmin _admin;
        private readonly CompletionLists _lists;
        private readonly MainThread _mainThread;
        private readonly ILogger _logger;

        // Set while keys are read in a window.
        private PromptWriter? _writer;

        public ServerConsole(IServerGame game, ServerAdmin admin, CompletionLists lists, MainThread mainThread, ILogger logger)
        {
            _game = game;
            _admin = admin;
            _lists = lists;
            _mainThread = mainThread;
            _logger = logger;
        }

        // Where the answers go. Console.Out is looked up on each line: a PromptWriter takes its place in a window.
        public Action<string> Print { get; set; } = line => Console.WriteLine(line);

        public void Listen()
        {
            _lists.Refresh();
            if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
            {
                ListenToKeys();
            }
            else
            {
                Listen(Console.In);
            }
        }

        // When the server stops, so the window doesn't end on an empty prompt.
        public void StopKeys()
        {
            _writer?.ClosePrompt();
        }

        // Reads lines until the input ends. Runs each one in a frame.
        public void Listen(TextReader input)
        {
            StartThread(() => Read(input));
        }

        // On the main thread.
        public void Execute(string line)
        {
            // The one argument is the rest of the line as typed: a player's name can hold spaces, also two in a row.
            var words = line.Trim(' ').Split(' ', 2);

            // A line typed while the server stops is dropped, the game's own too: the world is saved by then.
            if (words[0].Length == 0 || _admin.IsStopping)
            {
                return;
            }

            try
            {
                Run(line, words[0], words.Length > 1 ? words[1].TrimStart(' ') : null);
            }
            catch (Exception e)
            {
                // From the game's own lines (RunLine): ServerAdmin answers for a command that throws.
                Say($"Error: {e.Message}");
            }

            _lists.Refresh();
        }

        private void Run(string line, string name, string? argument)
        {
            var command = _admin.Commands.Find(name);
            var isHelp = name.Equals(CommandCompleter.HelpCommand, StringComparison.OrdinalIgnoreCase);
            var isClear = name.Equals(CommandCompleter.ClearCommand, StringComparison.OrdinalIgnoreCase);
            var isOurs = command != null || isHelp || isClear;
            if (!isOurs && _game.RunLine(line))
            {
                return;
            }

            Say($"> {line}");
            if (command != null)
            {
                Run(command, argument);
            }
            else if (isHelp)
            {
                ShowHelp();
            }
            else if (isClear)
            {
                // Only in a window; a log file or a pipe has nothing to clear.
                _writer?.ClearScreen();
            }
            else
            {
                Say($"Unknown command: {name}");
            }
        }

        private void Run(AdminCommand command, string? argument)
        {
            var takesArgument = command.argument != null;
            if (takesArgument != (argument != null))
            {
                Say($"Use: {Usage(command)}");
                return;
            }

            Say(_admin.Execute(command.name, argument).message);
        }

        private void ShowHelp()
        {
            Say("Commands:");
            foreach (var command in _admin.Commands.all)
            {
                Say($"  {Usage(command),-18} {command.description}");
            }

            Say($"  {CommandCompleter.ClearCommand,-18} Clears the window.");
        }

        // A console that can't be written to (its window is gone, or the disk its output goes to is full) must not
        // take the server down with it.
        private void Say(string line)
        {
            try
            {
                Print(line);
            }
            catch (Exception)
            {
                // Nobody sees the answer.
            }
        }

        private static string Usage(AdminCommand command)
        {
            return command.argument == null ? command.name : $"{command.name} <{command.argument}>";
        }

        // A window someone types in. Console.Out becomes a PromptWriter, so log lines print
        // above the line being typed.
        private void ListenToKeys()
        {
            // A stream of its own, not the old Console.Out: on Linux and macOS a thread still writing through that one
            // and the key reader could each wait for the other's lock.
            var output = new StreamWriter(Console.OpenStandardOutput(), Console.Out.Encoding) { AutoFlush = true };
            var writer = new PromptWriter(output);
            _writer = writer;
            var editor = new LineEditor(new CommandCompleter(_admin.Commands, _lists));
            Console.SetOut(writer);
            writer.Lock = Console.Out;
            StartThread(() => ReadKeys(writer, editor));
        }

        private static void StartThread(ThreadStart read)
        {
            new Thread(read) { IsBackground = true, Name = "Server console" }.Start();
        }

        private void ReadKeys(PromptWriter writer, LineEditor editor)
        {
            try
            {
                lock (writer.Lock)
                {
                    writer.Draw("", 0, "");
                }

                while (true)
                {
                    var key = Console.ReadKey(intercept: true);
                    lock (writer.Lock)
                    {
                        var line = editor.Handle(key);
                        if (editor.Options.Count > 0)
                        {
                            writer.PrintAbove(string.Join("  ", editor.Options));
                        }

                        writer.Draw(editor.Text, editor.Cursor, editor.Hint);
                        if (line != null)
                        {
                            _mainThread.Post(_ => Execute(line), null);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                // Out of this thread it would end the process, without a save.
                writer.ClosePrompt();
                _logger.Log(LogLevel.Warn, $"The console stopped reading keys: {e.Message}");
            }
        }

        private void Read(TextReader input)
        {
            try
            {
                while (input.ReadLine() is { } line)
                {
                    _mainThread.Post(_ => Execute(line), null);
                }
            }
            catch (IOException e)
            {
                _logger.Log(LogLevel.Warn, $"The console stopped reading: {e.Message}");
            }
        }
    }
}
