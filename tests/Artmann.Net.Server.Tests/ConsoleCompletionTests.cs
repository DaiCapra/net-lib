namespace Artmann.Net.Server.Tests
{
    public class ConsoleCompletionTests : ServerTestBase
    {
        private CommandCompleter Completer()
        {
            return new CommandCompleter(server.Admin.Commands, new CompletionLists(game.Session, setup.bans, setup.admins));
        }

        [Test]
        public void Tab_Completes_A_Command_And_Adds_A_Space_For_Its_Argument()
        {
            Assert.That(Completer().Complete("prom").line, Is.EqualTo("promote "));
            Assert.That(Completer().Complete("stat").line, Is.EqualTo("status"));
            Assert.That(Completer().Complete("cle").line, Is.EqualTo("clear"));
        }

        [Test]
        public void Several_Matches_Are_Listed()
        {
            var completion = Completer().Complete("s");

            Assert.That(completion.options, Is.EquivalentTo(new[] { "status", "save", "stop" }));
        }

        [Test]
        public void Player_Names_Complete_After_A_Player_Command()
        {
            server.Listen();
            var completer = Completer();
            Join();

            Assert.That(completer.Complete("kick cl").line, Is.EqualTo("kick Client"));
        }

        [Test]
        public void Names_With_Spaces_Complete()
        {
            server.Listen();
            var completer = Completer();
            Join("Jo Smith");
            Join("Jo Smythe");

            Assert.That(completer.Complete("kick jo smi").line, Is.EqualTo("kick Jo Smith"));
            Assert.That(completer.Complete("kick Jo S").options, Is.EqualTo(new[] { "Jo Smith", "Jo Smythe" }));
            Assert.That(completer.Hint("promote Jo "), Is.EqualTo("Smith"));
            Assert.That(completer.Complete("kick Jo Smith now").line, Is.EqualTo("kick Jo Smith now"), "nothing starts with that");
        }

        [Test]
        public void Choices_Complete()
        {
            Assert.That(Completer().Complete("mode d").line, Is.EqualTo("mode Down"));
        }

        [Test]
        public void Hint_Is_The_Rest_Of_The_First_Match()
        {
            Assert.That(Completer().Hint("pla"), Is.EqualTo("yers"));
            Assert.That(Completer().Hint(""), Is.Empty);
            Assert.That(Completer().Hint("mode "), Is.EqualTo("Up"), "an argument shows before a letter is typed");
        }

        [Test]
        public void Editor_Takes_Keys_History_And_Tab()
        {
            var editor = new LineEditor(Completer());

            Type(editor, "sta");
            editor.Handle(Key(ConsoleKey.Tab));
            Assert.That(editor.Text, Is.EqualTo("status"));
            Assert.That(editor.Handle(Key(ConsoleKey.Enter)), Is.EqualTo("status"));
            Assert.That(editor.Text, Is.Empty);

            editor.Handle(Key(ConsoleKey.UpArrow));
            Assert.That(editor.Text, Is.EqualTo("status"));

            editor.Handle(Key(ConsoleKey.Escape));
            Type(editor, "pla");
            editor.Handle(Key(ConsoleKey.RightArrow));
            Assert.That(editor.Text, Is.EqualTo("players"), "Right at the end takes the hint");
        }

        [Test]
        public void Tab_Goes_Through_Several_Matches_And_Shift_Tab_Back()
        {
            var editor = new LineEditor(Completer());
            Type(editor, "s");

            editor.Handle(Key(ConsoleKey.Tab));
            var first = editor.Text;
            Assert.That(editor.Options, Has.Count.EqualTo(3), "the first Tab lists them");
            editor.Handle(Key(ConsoleKey.Tab));
            var second = editor.Text;
            editor.Handle(new ConsoleKeyInfo('\0', ConsoleKey.Tab, true, false, false));

            Assert.That(new[] { "status", "save", "stop" }, Does.Contain(first));
            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(editor.Text, Is.EqualTo(first));
        }

        [Test]
        public void Command_In_Upper_Case_Completes_Its_Argument()
        {
            Assert.That(Completer().Complete("MODE d").line, Is.EqualTo("MODE Down"));
        }

        [Test]
        public void Admin_Without_A_Name_Is_Skipped()
        {
            setup.admins.Add(null, new byte[] { 1 });
            setup.admins.Add("Sam", new byte[] { 2 });
            var lists = new CompletionLists(game.Session, setup.bans, setup.admins);
            lists.Refresh();
            var completer = new CommandCompleter(server.Admin.Commands, lists);

            Assert.That(completer.Hint("demote "), Is.EqualTo("Sam"));
        }

        [Test]
        public void Editor_Moves_Over_And_Removes_A_Whole_Emoji()
        {
            var editor = new LineEditor(Completer());
            Type(editor, "a😀b");

            editor.Handle(Key(ConsoleKey.LeftArrow));
            editor.Handle(Key(ConsoleKey.LeftArrow));
            Assert.That(editor.Cursor, Is.EqualTo(1));
            editor.Handle(Key(ConsoleKey.RightArrow));
            Assert.That(editor.Cursor, Is.EqualTo(3));
            editor.Handle(Key(ConsoleKey.Backspace));
            Assert.That(editor.Text, Is.EqualTo("ab"));

            Type(editor, "😀");
            editor.Handle(Key(ConsoleKey.LeftArrow));
            editor.Handle(Key(ConsoleKey.Delete));
            Assert.That(editor.Text, Is.EqualTo("ab"));
        }

        private static void Type(LineEditor editor, string text)
        {
            foreach (var c in text)
            {
                editor.Handle(new ConsoleKeyInfo(c, ConsoleKey.A, false, false, false));
            }
        }

        private static ConsoleKeyInfo Key(ConsoleKey key)
        {
            return new ConsoleKeyInfo('\0', key, false, false, false);
        }
    }
}
