using System.Text.Json.Nodes;
using Artmann.Net.Tests;

namespace Artmann.Net.Server.Tests
{
    // A game with one number as its world, which counts up every frame it isn't paused. It notes what the server asks.
    public class CounterServer : IServerGame
    {
        public static readonly AdminCommand[] Commands =
        {
            new() { name = "mode", description = "How the number counts.", argument = "mode", choices = new[] { "Up", "Down" }, isInGame = true },
            new() { name = "save", description = "Saves the number now.", isInGame = true },
        };

        public readonly CounterGame world = new();
        public readonly List<string> log = new();
        public Action onFrame = () => { };
        public bool isPaused;
        public bool canSave = true;

        // Before a command or a save, for one that throws.
        public Action onExecute = () => { };
        public Action onSave = () => { };

        // What 'save' waits for.
        public TaskCompletionSource<bool> write = new();

        public CounterServer()
        {
            Session = new HostSession(world) { sendInterval = 0f };
            world.host = Session;
        }

        public HostSession Session { get; }
        public int FrameCount { get; private set; }

        public void Frame(float seconds)
        {
            FrameCount++;
            onFrame();
            world.StartFrame();
            Session.Receive(seconds);
            world.value += isPaused ? 0 : 1;
            Session.Update(seconds);
        }

        public GameStatus Status()
        {
            return new GameStatus { text = $"at {world.value}", details = new JsonObject { ["value"] = world.value } };
        }

        public void Pause(bool shouldSave)
        {
            isPaused = true;
            log.Add(shouldSave ? "save and pause" : "pause");
        }

        public void Resume()
        {
            isPaused = false;
            log.Add("resume");
        }

        public bool Save(string slot)
        {
            log.Add($"save {slot ?? "on stop"}");
            onSave();
            return canSave;
        }

        public AdminResult Execute(string command, string argument)
        {
            log.Add($"{command} {argument}".Trim());
            onExecute();
            var result = AdminResult.Done($"Did {command}.");
            if (command == "save")
            {
                result.end = EndOf(write.Task);
            }

            return result;
        }

        public bool RunLine(string line)
        {
            log.Add($"line {line}");
            return line.StartsWith("cheat");
        }

        private static async Task<AdminResult> EndOf(Task<bool> write)
        {
            return await write ? AdminResult.Done("Saved.") : AdminResult.Refused("Not saved.");
        }
    }

    public class ListLogger : ILogger
    {
        public readonly List<string> lines = new();

        public void Log(LogLevel level, string message)
        {
            lines.Add($"{level} {message}");
        }
    }
}
