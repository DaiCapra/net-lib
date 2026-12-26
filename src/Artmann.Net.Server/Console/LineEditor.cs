using System.Text;

namespace Artmann.Net.Server
{
    // The line being typed in the server's window: editing keys, history on Up and Down,
    // Tab completion. With several matches, Tab goes through them and Shift+Tab back.
    // Knows nothing of the screen; PromptWriter draws it.
    public class LineEditor
    {
        private const int MaxHistory = 100;

        private readonly CommandCompleter _completer;
        private readonly StringBuilder _text = new();
        private readonly List<string> _history = new();
        private int _historyIndex;
        private readonly List<string> _cycle = new();
        private string _cycleHead = "";
        private int _cycleIndex;

        public LineEditor(CommandCompleter completer)
        {
            _completer = completer;
        }

        public string Text => _text.ToString();
        public int Cursor { get; private set; }

        // Greyed after the text while the cursor is at its end.
        public string Hint => Cursor == _text.Length ? _completer.Hint(Text) : "";

        // Matches from the last Tab that had several; empty otherwise.
        public List<string> Options { get; } = new();

        // The line when Enter was pressed, else null.
        public string Handle(ConsoleKeyInfo key)
        {
            Options.Clear();
            if (key.Key != ConsoleKey.Tab)
            {
                _cycle.Clear();
            }

            switch (key.Key)
            {
                case ConsoleKey.Enter:
                    return Submit();
                case ConsoleKey.Tab:
                    var isBack = (key.Modifiers & ConsoleModifiers.Shift) != 0;
                    if (_cycle.Count > 0)
                    {
                        Step(isBack ? -1 : 1);
                    }
                    else
                    {
                        Complete(isBack);
                    }

                    break;
                case ConsoleKey.Backspace:
                    if (Cursor > 0)
                    {
                        var end = Cursor;
                        Cursor = TextColumns.Before(Text, end);
                        _text.Remove(Cursor, end - Cursor);
                    }

                    break;
                case ConsoleKey.Delete:
                    if (Cursor < _text.Length)
                    {
                        _text.Remove(Cursor, TextColumns.After(Text, Cursor) - Cursor);
                    }

                    break;
                case ConsoleKey.LeftArrow:
                    Cursor = TextColumns.Before(Text, Cursor);
                    break;
                case ConsoleKey.RightArrow:
                    MoveRight();
                    break;
                case ConsoleKey.Home:
                    Cursor = 0;
                    break;
                case ConsoleKey.End:
                    Cursor = _text.Length;
                    break;
                case ConsoleKey.UpArrow:
                    Recall(_historyIndex - 1);
                    break;
                case ConsoleKey.DownArrow:
                    Recall(_historyIndex + 1);
                    break;
                case ConsoleKey.Escape:
                    Set("");
                    break;
                default:
                    if (!char.IsControl(key.KeyChar))
                    {
                        _text.Insert(Cursor++, key.KeyChar);
                    }

                    break;
            }

            return null;
        }

        private string Submit()
        {
            var line = Text;
            if (line.Trim().Length > 0 && (_history.Count == 0 || _history[^1] != line))
            {
                _history.Add(line);
                if (_history.Count > MaxHistory)
                {
                    _history.RemoveAt(0);
                }
            }

            _historyIndex = _history.Count;
            Set("");
            return line;
        }

        // Several matches: the first (or with Shift, the last) goes in, and the rest are listed.
        private void Complete(bool isBack)
        {
            var completion = _completer.Complete(Text);
            if (completion.options.Count < 2)
            {
                Set(completion.line);
                return;
            }

            _cycle.AddRange(completion.options);
            _cycleHead = completion.head;
            _cycleIndex = isBack ? _cycle.Count - 1 : 0;
            Set(_cycleHead + _cycle[_cycleIndex]);
            Options.AddRange(completion.options);
        }

        private void Step(int direction)
        {
            _cycleIndex = (_cycleIndex + direction + _cycle.Count) % _cycle.Count;
            Set(_cycleHead + _cycle[_cycleIndex]);
        }

        // At the end of the line, Right takes the greyed hint.
        private void MoveRight()
        {
            if (Cursor < _text.Length)
            {
                Cursor = TextColumns.After(Text, Cursor);
                return;
            }

            _text.Append(Hint);
            Cursor = _text.Length;
        }

        // Past the newest entry is an empty line.
        private void Recall(int index)
        {
            if (index < 0 || index > _history.Count)
            {
                return;
            }

            _historyIndex = index;
            Set(index == _history.Count ? "" : _history[index]);
        }

        private void Set(string text)
        {
            _text.Clear();
            _text.Append(text);
            Cursor = _text.Length;
        }
    }
}
