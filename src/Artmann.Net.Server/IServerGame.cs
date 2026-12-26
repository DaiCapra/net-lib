using System.Text.Json.Nodes;

namespace Artmann.Net.Server
{
    // What a game gives its dedicated server. Its world is open before the server gets it. Everything is called on
    // the main thread.
    public interface IServerGame
    {
        // The players and their links. The server listens with it, and stops it at the end.
        HostSession Session { get; }

        // One frame: Session.Receive, the world's ticks, Session.Update. Runs while the world is paused too.
        void Frame(float seconds);

        // The world's part of the 'status' command.
        GameStatus Status();

        // The last player left, or the server just started. shouldSave: someone played since the last pause. A save
        // can wait for one that is still being written.
        void Pause(bool shouldSave);

        // A player joined the paused world.
        void Resume();

        // Saves the world and waits for the write. False when it failed. The slot is null for the save when the
        // server stops. After a crash it is a name for a save beside the others, since the world may be broken.
        bool Save(string? slot);

        // Runs one of the game's own commands (ServerSetup.commands).
        AdminResult Execute(string command, string? argument) => AdminResult.Refused($"Unknown command '{command}'.");

        // A line typed in the server's window that is none of its commands: a game with a console of its own runs it
        // there and prints the answer. False when it doesn't take the line.
        bool RunLine(string line) => false;
    }

    public class GameStatus
    {
        // One line, like "'Home' day 3 12:40, paused".
        public string text = "";

        // The same as values, for scripts (--json).
        public JsonObject details = new();
    }
}
