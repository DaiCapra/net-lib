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

        // A player's name can hold spaces, so the one argument is the rest of the line.
        [Test]
        public void Argument_Takes_The_Rest_Of_The_Line()
        {
            server.Console.Execute("kick Jo Smith");

            Assert.That(_lines, Has.Some.Contains("No player 'Jo Smith'"));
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
    }
}
