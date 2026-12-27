using System.Text;

namespace Artmann.Net.Server.Tests
{
    public class ConsolePromptTests
    {
        private const int Width = 40;

        [Test]
        public void Line_Goes_Above_The_Prompt()
        {
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => Width);
            writer.Draw("status", 2, "");

            writer.WriteLine("a line that is longer");

            Assert.That(screen.Rows, Is.EqualTo(new[] { "a line that is longer", "> status" }));
            Assert.That(screen.Column, Is.EqualTo(4), "the cursor is where it was");
        }

        [Test]
        public void Shorter_Text_Leaves_Nothing_Behind()
        {
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => Width);

            writer.Draw("promote", 7, "");
            writer.Draw("p", 1, "");

            Assert.That(screen.Rows, Is.EqualTo(new[] { "> p" }));
            Assert.That(screen.Column, Is.EqualTo(3));
        }

        // The window fits 9 characters after the prompt.
        [TestCase(16, "> hijklmnop")]
        [TestCase(0, "> abcdefghi")]
        [TestCase(5, "> bcdefghij")]
        public void Long_Text_Shows_The_Part_Around_The_Cursor(int cursor, string expected)
        {
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => 12);

            writer.Draw("abcdefghijklmnop", cursor, "");

            Assert.That(screen.Rows, Is.EqualTo(new[] { expected }));
        }

        [Test]
        public void Wide_Characters_Are_Erased_Whole()
        {
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => Width);
            writer.Draw("日本", 2, "");
            Assert.That(screen.Column, Is.EqualTo(6));

            writer.ClosePrompt();

            Assert.That(screen.Rows, Is.EqualTo(new[] { "" }));
        }

        [Test]
        public void Window_Without_A_Width_Still_Shows_The_Text()
        {
            foreach (var width in new Func<int>[] { () => 0, () => throw new IOException("no window") })
            {
                var screen = new Screen();
                new PromptWriter(screen, width).Draw("status", 6, "");
                Assert.That(screen.Rows, Is.EqualTo(new[] { "> status" }));
            }
        }

        [Test]
        public void Unfinished_Line_Is_Shown_On_Flush_And_At_The_End()
        {
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => Width);

            writer.Write("one");
            writer.Flush();
            writer.Write("two");
            writer.ClosePrompt();

            Assert.That(screen.Rows, Is.EqualTo(new[] { "one", "two", "" }));
        }

        // The log's line is out by then; the key reader's own Draw tells that the window is gone.
        [Test]
        public void Broken_Prompt_Does_Not_Fail_The_Line_Above_It()
        {
            var screen = new Screen { isPromptBroken = true };
            var writer = new PromptWriter(screen, () => Width);

            Assert.That(() => writer.WriteLine("hello"), Throws.Nothing);
            Assert.That(screen.Rows, Is.EqualTo(new[] { "hello", "" }));
            Assert.That(() => writer.Draw("", 0, ""), Throws.InstanceOf<IOException>());
        }

        [Test]
        public void Close_Does_Not_Wait_For_A_Blocked_Window()
        {
            var writer = new PromptWriter(new Screen(), () => Width);
            Task close;
            lock (writer.Lock)
            {
                close = Task.Run(writer.ClosePrompt);
                Assert.That(close.Wait(10000), Is.True);
            }
        }

        // Text selected in the window: the lock is free, and the write itself waits.
        [Test]
        public void Close_Does_Not_Wait_For_A_Write_That_Blocks()
        {
            using var open = new ManualResetEventSlim();
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => Width);
            writer.Draw("status", 6, "");
            screen.onWrite = () => open.Wait(20000);

            try
            {
                Assert.That(Task.Run(writer.ClosePrompt).Wait(10000), Is.True);
            }
            finally
            {
                open.Set();
            }

            Assert.That(() => screen.Rows, Is.EqualTo(new[] { "" }).After(5000, 20), "the prompt goes once the window writes again");
            writer.Draw("status", 6, "");
            Assert.That(screen.Rows, Is.EqualTo(new[] { "" }));
        }

        // Drawn two columns wide: erasing one more or less would leave a part of the prompt.
        [TestCase("a", 1)]
        [TestCase("\u2606", 1)]
        [TestCase("\u231A", 2)]
        [TestCase("\u26A1", 2)]
        [TestCase("\u2705", 2)]
        [TestCase("\u2B50", 2)]
        [TestCase("\U0001F197", 2)]
        [TestCase("\U0001F600", 2)]
        public void Erases_As_Many_Columns_As_The_Text_Takes(string text, int columns)
        {
            var screen = new StringWriter();
            var writer = new PromptWriter(screen, () => Width);
            writer.Draw(text, text.Length, "");
            screen.GetStringBuilder().Clear();

            writer.ClosePrompt();

            Assert.That(screen.ToString(), Is.EqualTo($"\r{new string(' ', PromptWriter.Prompt.Length + columns)}\r"));
        }

        // As on Linux and macOS: every write takes the lock of the Console.Out it is made for.
        [Test]
        public void Log_And_Keys_Do_Not_Wait_For_Each_Other()
        {
            var screen = new Screen();
            var writer = new PromptWriter(screen, () => Width);
            var consoleOut = TextWriter.Synchronized(writer);
            screen.consoleOut = consoleOut;
            writer.Lock = consoleOut;

            var log = Task.Run(() => Repeat(() => consoleOut.WriteLine("line")));
            var keys = Task.Run(() => Repeat(() =>
            {
                lock (writer.Lock)
                {
                    writer.Draw("text", 4, "");
                }
            }));

            Assert.That(Task.WaitAll([log, keys], 20000), Is.True);
        }

        private static void Repeat(Action action)
        {
            for (var i = 0; i < 2000; i++)
            {
                action();
            }
        }

        // What a window shows of what is written to it. It never wraps.
        private class Screen : TextWriter
        {
            private readonly List<StringBuilder> _rows = new() { new StringBuilder() };
            public object consoleOut = new();
            public bool isPromptBroken;
            public Action onWrite = () => { };

            public override Encoding Encoding => Encoding.UTF8;
            public int Column { get; private set; }
            public List<string> Rows => _rows.Select(row => row.ToString().Replace("\0", "").TrimEnd()).ToList();

            public override void Write(string value)
            {
                onWrite();
                if (isPromptBroken && value.Contains(PromptWriter.Prompt))
                {
                    throw new IOException("gone");
                }

                lock (consoleOut)
                {
                    foreach (var c in value)
                    {
                        Write(c);
                    }
                }
            }

            public override void WriteLine(string value)
            {
                Write(value + "\n");
            }

            public override void Write(char value)
            {
                if (value == '\r')
                {
                    Column = 0;
                }
                else if (value == '\n')
                {
                    _rows.Add(new StringBuilder());
                    Column = 0;
                }
                else
                {
                    Put(value);

                    // The second column of a wide one.
                    if (value >= '\u1100')
                    {
                        Put('\0');
                    }
                }
            }

            private void Put(char value)
            {
                var row = _rows[^1];
                row.Length = Math.Max(row.Length, Column + 1);
                row[Column++] = value;
            }
        }
    }
}
