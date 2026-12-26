using System.Text.Json.Serialization;

namespace Artmann.Net.Server
{
    // What an admin command did: a line for people, and data for scripts (--json).
    public class AdminResult
    {
        public bool ok;
        public string message = "";
        public object? data;

        // For a command that goes on after its answer, like a save in the background: how it ended. The CLI waits for
        // it; the console and the game show the first answer.
        [JsonIgnore] public Task<AdminResult>? end;

        public static AdminResult Done(string message, object? data = null)
        {
            return new AdminResult { ok = true, message = message, data = data };
        }

        public static AdminResult Refused(string message)
        {
            return new AdminResult { ok = false, message = message };
        }
    }

    public class PlayerEntry
    {
        public int id;
        public string name = "";
        public string? address;

        public static PlayerEntry Of(NetPlayer player, string? address)
        {
            return new PlayerEntry { id = player.id, name = player.name, address = address };
        }
    }
}
