using System.Text;

namespace Artmann.Net.Server
{
    // Console.Out while the server reads keys. Every line written (logs, command answers)
    // lifts the prompt out of the way, prints above it, and draws it again, so typing is
    // never cut by a log line.
    //
    // The cursor is only moved by what is written: on Linux and macOS, Console.CursorLeft waits
    // for the key reader, so for the next key.
    public class PromptWriter : TextWriter
    {
        public const string Prompt = "> ";

        // For a window that doesn't tell its width.
        private const int DefaultWidth = 80;

        // A window that blocks writes (text is selected in it) must not hold up the server's end.
        private const int CloseWaitMs = 500;

        private readonly TextWriter _out;
        private readonly Func<int> _windowWidth;
        private readonly StringBuilder _pending = new();
        private string _text = "";
        private string _hint = "";
        private int _cursor;

        // In columns.
        private int _drawn;
        private volatile bool _isClosed;

        // windowWidth: null asks the console.
        public PromptWriter(TextWriter output, Func<int>? windowWidth = null)
        {
            _out = output;
            _windowWidth = windowWidth ?? (() => Console.WindowWidth);
        }

        public override Encoding Encoding => _out.Encoding;

        // The key reader's lock: drawing and writing never mix. Once this is Console.Out, set it to that very object.
        // Whoever writes to Console.Out holds it already, and on Linux and macOS the console takes it inside
        // each call: with a lock of our own, two threads could each wait for the other's.
        public object Lock { get; set; } = new();

        public override void Write(char value)
        {
            lock (Lock)
            {
                if (value == '\n')
                {
                    PrintPending();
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

            lock (Lock)
            {
                foreach (var c in value)
                {
                    Write(c);
                }
            }
        }

        public override void WriteLine(string value)
        {
            lock (Lock)
            {
                Write(value);
                Write('\n');
            }
        }

        // A line without its end is shown as it is.
        public override void Flush()
        {
            lock (Lock)
            {
                if (_pending.Length > 0)
                {
                    PrintPending();
                }
            }
        }

        // Call while holding Lock. Throws when the window is gone.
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
            lock (Lock)
            {
                Console.Clear();
                _drawn = 0;
                TryRedraw();
            }
        }

        // The server stopped: the prompt goes and isn't drawn again.
        public void ClosePrompt()
        {
            _isClosed = true;

            // On a thread of its own: both the lock and the write itself can wait for as long as the window blocks.
            var eraser = new Thread(ErasePrompt) { IsBackground = true, Name = "Server console end" };
            eraser.Start();
            eraser.Join(CloseWaitMs);
        }

        // A line above the prompt, then the prompt again.
        public void PrintAbove(string line)
        {
            lock (Lock)
            {
                Erase();
                _out.WriteLine(line);
                TryRedraw();
            }
        }

        private void PrintPending()
        {
            var line = _pending.ToString();
            _pending.Clear();
            PrintAbove(line);
        }

        private void ErasePrompt()
        {
            try
            {
                lock (Lock)
                {
                    Flush();
                    Erase();
                }
            }
            catch (Exception)
            {
                // The window is gone, and the prompt with it.
            }
        }

        private void Erase()
        {
            if (_drawn == 0)
            {
                return;
            }

            _out.Write($"\r{new string(' ', _drawn)}\r");
            _out.Flush();
            _drawn = 0;
        }

        // The line above it is printed: a prompt that can't be drawn doesn't make that fail.
        private void TryRedraw()
        {
            try
            {
                Redraw();
            }
            catch (Exception)
            {
                // The key reader's next Draw tells.
            }
        }

        private void Redraw()
        {
            if (_isClosed)
            {
                return;
            }

            // Longer than the window would wrap, and \r only goes back one row.
            var room = Math.Max(0, WindowWidth() - Prompt.Length - 1);
            var (start, end) = VisiblePart(room);
            var text = _text.Substring(start, end - start);
            var length = Prompt.Length + TextColumns.Of(text);
            var hintLength = TextColumns.Of(_hint);
            var hasHint = hintLength > 0 && length + hintLength <= Prompt.Length + room;

            _out.Write($"\r{Prompt}{text}");
            _out.Flush();
            if (hasHint)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                _out.Write(_hint);
                _out.Flush();
                Console.ResetColor();
                length += hintLength;
            }

            if (_drawn > length)
            {
                _out.Write(new string(' ', _drawn - length));
            }

            // Written again up to the cursor, which leaves it there.
            _out.Write($"\r{Prompt}{_text.Substring(start, _cursor - start)}");
            _out.Flush();
            _drawn = length;
        }

        // What fits of the text: its end, or the part around a cursor that is further left.
        private (int start, int end) VisiblePart(int room)
        {
            var start = StartBefore(_text.Length, room);
            if (_cursor < start)
            {
                start = StartBefore(_cursor, room / 2);
            }

            var end = start;
            var left = room;
            while (end < _text.Length)
            {
                var next = TextColumns.After(_text, end);
                left -= TextColumns.Of(_text.Substring(end, next - end));
                if (left < 0)
                {
                    break;
                }

                end = next;
            }

            return (start, end);
        }

        // As far before the index as the room goes.
        private int StartBefore(int index, int room)
        {
            while (index > 0)
            {
                var previous = TextColumns.Before(_text, index);
                room -= TextColumns.Of(_text.Substring(previous, index - previous));
                if (room < 0)
                {
                    break;
                }

                index = previous;
            }

            return index;
        }

        private int WindowWidth()
        {
            try
            {
                var width = _windowWidth();
                return width > 0 ? width : DefaultWidth;
            }
            catch (Exception)
            {
                return DefaultWidth;
            }
        }
    }
}
