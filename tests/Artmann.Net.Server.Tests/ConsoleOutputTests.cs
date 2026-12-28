namespace Artmann.Net.Server.Tests
{
    // The answers on Console.Out, as a server prints them.
    public class ConsoleOutputTests : ServerTestBase
    {
        private const int WaitMs = 10000;

        private TextWriter _before;
        private SlowWriter _output;

        [SetUp]
        public void TakeOutput()
        {
            _before = Console.Out;
            _output = new SlowWriter();
            Console.SetOut(_output);
        }

        [TearDown]
        public void GiveOutputBack()
        {
            _output.open.Set();

            // The console's thread still writes what was queued, to whatever Console.Out is by then: the next test's.
            var isDone = _output.thread?.Join(WaitMs) ?? true;
            Console.SetOut(_before);
            _output.Dispose();
            Assert.That(isDone, Is.True, "the console's thread still writes");
        }

        [Test]
        public void Last_Answers_Are_Written_When_The_Server_Stops()
        {
            _output.open.Set();
            server.Console.Execute("mode Up");
            server.Console.Execute("nonsense");

            server.Console.StopKeys();

            Assert.That(_output.Lines, Is.EqualTo(new[] { "> mode Up", "Did mode.", "> nonsense", "Unknown command: nonsense" }));
        }

        // As a pipe that nobody reads from.
        [Test]
        public void Blocked_Output_Holds_Up_Neither_The_Game_Nor_The_Stop()
        {
            var commands = Task.Run(() =>
            {
                for (var i = 0; i < 2000; i++)
                {
                    server.Console.Execute("mode Up");
                }
            });
            Assert.That(commands.Wait(WaitMs), Is.True, "a command waited for the output");
            Assert.That(_output.reached.Wait(WaitMs), Is.True, "setup: a write is blocked");

            Assert.That(Task.Run(server.Console.StopKeys).Wait(WaitMs), Is.True, "the stop waited for the output");
        }

        // Takes no line until it is open.
        private class SlowWriter : StringWriter
        {
            public readonly ManualResetEventSlim reached = new();
            public readonly ManualResetEventSlim open = new();
            private readonly List<string> _lines = new();

            // The one that writes.
            public volatile Thread thread;

            public List<string> Lines
            {
                get
                {
                    lock (_lines)
                    {
                        return _lines.ToList();
                    }
                }
            }

            public override void WriteLine(string value)
            {
                thread = Thread.CurrentThread;
                reached.Set();
                open.Wait(2 * WaitMs);
                lock (_lines)
                {
                    _lines.Add(value);
                }
            }
        }
    }
}
