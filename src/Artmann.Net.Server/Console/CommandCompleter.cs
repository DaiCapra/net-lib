namespace Artmann.Net.Server
{
    public class Completion
    {
        // The line after Tab.
        public string line;

        // The line before the word being completed; each option goes after it.
        public string head = "";

        // Every match when there is more than one, to list under the prompt.
        public readonly List<string> options = new();
    }

    // Tab completion for the server's console: the command first, then its one argument
    // (a player, an admin, a banned address or one of the command's own words).
    public class CommandCompleter
    {
        public const string HelpCommand = "help";
        public const string ClearCommand = "clear";

        private readonly AdminCommands _commands;
        private readonly CompletionLists _lists;
        private readonly List<string> _candidates = new();
        private readonly List<string> _matches = new();

        public CommandCompleter(AdminCommands commands, CompletionLists lists)
        {
            _commands = commands;
            _lists = lists;
        }

        public Completion Complete(string line)
        {
            var head = Match(line, out var partial, out var isCommand);
            var completion = new Completion { line = line, head = head };
            if (_matches.Count == 0)
            {
                return completion;
            }

            if (_matches.Count == 1)
            {
                var takesArgument = isCommand && _commands.Find(_matches[0])?.argument != null;
                completion.line = head + _matches[0] + (takesArgument ? " " : "");
                return completion;
            }

            var common = CommonPrefix(_matches);
            if (common.Length > partial.Length)
            {
                completion.line = head + common;
            }

            completion.options.AddRange(_matches);
            return completion;
        }

        // The rest of the first match, shown greyed after what was typed.
        public string Hint(string line)
        {
            // After "promote " the first player shows at once; an empty line shows nothing.
            Match(line, out var partial, out var isCommand);
            var isEmpty = isCommand && partial.Length == 0;
            return isEmpty || _matches.Count == 0 ? "" : _matches[0].Substring(partial.Length);
        }

        // Fills _matches; returns the part of the line before the word being completed.
        private string Match(string line, out string partial, out bool isCommand)
        {
            _candidates.Clear();
            _matches.Clear();
            var space = line.IndexOf(' ');
            isCommand = space < 0;
            if (isCommand)
            {
                partial = line;
                _candidates.Add(HelpCommand);
                _candidates.Add(ClearCommand);
                foreach (var command in _commands.all)
                {
                    _candidates.Add(command.name);
                }
            }
            else
            {
                partial = line.Substring(space + 1);
                AddArguments(_commands.Find(line.Substring(0, space)));
            }

            // One argument only: past it there is nothing to complete.
            if (partial.IndexOf(' ') >= 0)
            {
                return line;
            }

            foreach (var candidate in _candidates)
            {
                var isMatch = candidate.StartsWith(partial, StringComparison.OrdinalIgnoreCase);
                if (isMatch && !_matches.Contains(candidate))
                {
                    _matches.Add(candidate);
                }
            }

            return line.Substring(0, line.Length - partial.Length);
        }

        private void AddArguments(AdminCommand? command)
        {
            if (command == null)
            {
                return;
            }

            _candidates.AddRange(command.choices);
            switch (command.argument)
            {
                case "player":
                    _candidates.AddRange(_lists.Players);
                    break;
                case "name":
                    _candidates.AddRange(_lists.Admins);
                    _candidates.AddRange(_lists.Players);
                    break;
                case "address":
                    _candidates.AddRange(_lists.Bans);
                    break;
            }
        }

        private static string CommonPrefix(List<string> words)
        {
            var prefix = words[0];
            foreach (var word in words)
            {
                var length = 0;
                while (length < prefix.Length && length < word.Length && char.ToLowerInvariant(prefix[length]) == char.ToLowerInvariant(word[length]))
                {
                    length++;
                }

                prefix = prefix.Substring(0, length);
            }

            return prefix;
        }
    }
}
