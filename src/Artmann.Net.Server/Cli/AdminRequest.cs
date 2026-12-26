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

        // The most bytes the system takes for a socket's path, without the zero at its end.
        private const int LinuxPathBytes = 107;
        private const int MacPathBytes = 103;

        // Throws ServerConfigException for a folder whose path is too long for a socket.
        public static string For(string id, string dataFolder)
        {
            var full = FullPathOf(dataFolder);
            if (!OperatingSystem.IsWindows())
            {
                var path = Path.Combine(full, SocketName);
                var maxBytes = OperatingSystem.IsLinux() ? LinuxPathBytes : MacPathBytes;
                if (Encoding.UTF8.GetByteCount(path) > maxBytes)
                {
                    throw new ServerConfigException($"The path {path} is too long, the system takes {maxBytes} bytes. Use a data folder with a shorter path.");
                }

                return path;
            }

            // One pipe per game and data folder, so two servers on one machine don't meet.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant()));
            return $"{id}-server-{Convert.ToHexString(hash, 0, 8)}";
        }

        // The same for "data" and "data/": a shell's Tab puts the slash there.
        public static string FullPathOf(string dataFolder)
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));
        }
    }
}
