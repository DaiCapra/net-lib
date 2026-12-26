using System.Text;

namespace Artmann.Net.Server
{
    // Console.Out while the server reads keys. Every line written (logs, command answers)
    // lifts the prompt out of the way, prints above it, and draws it again, so typing is
    // never cut by a log line.
    public class PromptWriter : TextWriter
    {
        public const string Prompt = "> ";

        private readonly TextWriter _out;
        private readonly object _lock = new();
        private readonly StringBuilder _pending = new();
        private string _text = "";
        private string _hint = "";
        private int _cursor;
        private int _drawn;
        private bool _isClosed;

        public PromptWriter(TextWriter output)
        {
            _out = output;
        }

        public override Encoding Encoding => _out.Encoding;

        // The key reader's lock: drawing and writing never mix.
        public object Lock => _lock;

        public override void Write(char value)
        {
            lock (_lock)
            {
                if (value == '\n')
                {
                    PrintAbove(_pending.ToString());
                    _pending.Clear();
                }
                else if (value != '\r')
                {
                    _pending.Append(value);
                }
            }
        }

        public override void Write(string value)
        {
            if (value == null)
            {
                return;
            }

            lock (_lock)
            {
                foreach (var c in value)
                {
                    Write(c);
                }
            }
        }

        public override void WriteLine(string value)
        {
            lock (_lock)
            {
                Write(value);
                Write('\n');
            }
        }

        // Call while holding Lock.
        public void Draw(string text, int cursor, string hint)
        {
            _text = text;
            _cursor = cursor;
            _hint = hint;
            Redraw();
        }

        // Empties the window; the prompt starts again at the top.
        public void ClearScreen()
        {
            lock (_lock)
            {
                Console.Clear();
                _drawn = 0;
                Redraw();
            }
        }

        // The server stopped: the prompt goes and isn't drawn again.
        public void ClosePrompt()
        {
            lock (_lock)
            {
                Erase();
                _isClosed = true;
            }
        }

        // A line above the prompt, then the prompt again.
        public void PrintAbove(string line)
        {
            lock (_lock)
            {
                Erase();
                _out.WriteLine(line);
                Redraw();
            }
        }

        private void Erase()
        {
            if (_drawn == 0)
            {
                return;
            }

            _out.Write('\r');
            _out.Write(new string(' ', _drawn));
            _out.Write('\r');
            _out.Flush();
            _drawn = 0;
        }

        private void Redraw()
        {
            if (_isClosed)
            {
                return;
            }

            // Longer than the window would wrap, and \r only goes back one row.
            var room = Math.Max(0, WindowWidth() - Prompt.Length - 1);
            var text = _text.Length > room ? _text.Substring(_text.Length - room) : _text;
            var hint = _hint.Length > room - text.Length ? "" : _hint;

            _out.Write('\r');
            _out.Write(Prompt);
            _out.Write(text);
            _out.Flush();
            if (hint.Length > 0)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                _out.Write(hint);
                _out.Flush();
                Console.ResetColor();
            }

            var length = Prompt.Length + text.Length + hint.Length;
            if (_drawn > length)
            {
                _out.Write(new string(' ', _drawn - length));
            }

            _out.Flush();
            _drawn = length;
            var hidden = _text.Length - text.Length;
            Console.CursorLeft = Prompt.Length + Math.Clamp(_cursor - hidden, 0, text.Length);
        }

        private static int WindowWidth()
        {
            try
            {
                return Console.WindowWidth;
            }
            catch (IOException)
            {
                return 120;
            }
        }
    }
}
