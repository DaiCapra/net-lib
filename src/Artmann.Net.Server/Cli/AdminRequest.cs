using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net.Server
{
    // One line of JSON from the CLI to the running server.
    public class AdminRequest
    {
        public string command;
        public string argument;
    }

    // Where the CLI finds the server of a data folder. Windows: a named pipe for this user.
    // Elsewhere: a socket file in the data folder (systemd can give a service its own /tmp).
    public static class AdminAddress
    {
        private const string SocketName = "admin.sock";

        public static string For(string id, string dataFolder)
        {
            var full = Path.GetFullPath(dataFolder);
            if (!OperatingSystem.IsWindows())
            {
                return Path.Combine(full, SocketName);
            }

            // One pipe per game and data folder, so two servers on one machine don't meet.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant()));
            return $"{id}-server-{Convert.ToHexString(hash, 0, 8)}";
        }
    }
}
