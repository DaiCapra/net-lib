namespace Artmann.Net.Server.Tests
{
    public class ServerConsoleTests : ServerTestBase
    {
        private readonly List<string> _lines = new();

        [SetUp]
        public void KeepLines()
        {
            _lines.Clear();
            server.Console.Print = _lines.Add;
            server.Listen();
        }

        // Typed lines arrive on another thread and run in a frame.
        [Test]
        public void Line_Runs_In_A_Frame()
        {
            Join();

            server.Console.Listen(new StringReader("kick Client\n"));
            Frames(() => game.Session.Players.Count == 0);

            Assert.That(_lines, Is.EqualTo(new[] { "> kick Client", "Kicked Client." }));
        }

        [Test]
        public void Help_Lists_Every_Command()
        {
            server.Console.Execute("help");

            foreach (var command in server.Admin.Commands.all)
            {
                Assert.That(_lines, Has.Some.Contains(command.description), command.name);
            }
        }

        [Test]
        public void Closed_Input_Is_Fine()
        {
            server.Console.Listen(new StringReader(""));
            var frames = game.FrameCount;
            Frames(() => game.FrameCount == frames + 10);

            Assert.That(logger.lines, Has.None.StartsWith("Error"));
        }

        // .NET gives some read errors as another exception. Out of the reading thread it would end the process.
        [Test]
        public void Input_That_Breaks_Is_Logged()
        {
            server.Console.Listen(new BrokenReader());

            Frames(() => logger.lines.Contains("Warn The console stopped reading: no access"));
        }

        // A player's name can hold spaces, so the one argument is the rest of the line.
        [Test]
        public void Argument_Takes_The_Rest_Of_The_Line()
        {
            server.Console.Execute("kick Jo Smith");

            Assert.That(_lines, Has.Some.Contains("No player 'Jo Smith'"));
        }

        // Two spaces in a row are part of the name too.
        [TestCase("Jo Smith")]
        [TestCase("Jo  Smith")]
        public void Completed_Name_With_Spaces_Is_Kicked(string name)
        {
            var completer = new CommandCompleter(server.Admin.Commands, new CompletionLists(game.Session, setup.bans, setup.admins));
            Join(name);

            server.Console.Execute(completer.Complete("kick jo ").line);

            Assert.That(_lines, Is.EqualTo(new[] { $"> kick {name}", $"Kicked {name}." }));
        }

        [Test]
        public void Thrown_Command_Is_Refused_And_Logged()
        {
            game.onExecute = () => throw new InvalidOperationException("boom");

            server.Console.Execute("mode Up");

            Assert.That(_lines, Is.EqualTo(new[] { "> mode Up", "'mode' failed: boom" }));
            Assert.That(logger.lines.Where(line => line.StartsWith("Error")).ToList(), Has.Count.EqualTo(1).And.Some.Contains("boom"));
        }

        [TestCase("status now", "Use: status")]
        [TestCase("kick", "Use: kick <player>")]
        public void Wrong_Number_Of_Words_Is_Refused(string line, string answer)
        {
            server.Console.Execute(line);

            Assert.That(_lines, Is.EqualTo(new[] { $"> {line}", answer }));
        }

        [Test]
        public void Other_Lines_Go_To_The_Game()
        {
            server.Console.Execute("cheat 5");
            Assert.That(_lines, Is.Empty);

            server.Console.Execute("nonsense");
            Assert.That(_lines, Is.EqualTo(new[] { "> nonsense", "Unknown command: nonsense" }));
        }

        [Test]
        public void Upper_And_Lower_Case_Are_The_Same()
        {
            server.Console.Execute("MODE Up");
            Assert.That(_lines, Is.EqualTo(new[] { "> MODE Up", "Did mode." }));

            server.Console.Execute("HELP");
            Assert.That(_lines, Does.Contain("Commands:"));
        }

        [Test]
        public void Console_That_Cannot_Be_Written_To_Does_Not_Stop_The_Server()
        {
            server.Console.Print = _ => throw new IOException("disk full");

            Assert.That(() => server.Console.Execute("mode Up"), Throws.Nothing);
            Assert.That(() => server.Console.Execute("nonsense"), Throws.Nothing);
            Assert.That(game.log, Does.Contain("mode Up"));
        }

        private class BrokenReader : TextReader
        {
            public override string ReadLine()
            {
                throw new UnauthorizedAccessException("no access");
            }
        }
    }
}
