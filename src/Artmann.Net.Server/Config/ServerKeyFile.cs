namespace Artmann.Net.Server
{
    // server.key: who this server is to its players (SecureKey), as base64. Written on the first run and kept from
    // then on. A secret: whoever has it can pass for this server.
    public static class ServerKeyFile
    {
        public const string FileName = "server.key";

        public static SecureKey Load(string folder)
        {
            var path = Path.Combine(folder, FileName);
            if (File.Exists(path))
            {
                return Read(path);
            }

            var key = SecureKey.Create();
            JsonFiles.WriteText(path, Convert.ToBase64String(key.PrivateKey));
            return key;
        }

        // Throws as Load does, but makes no file.
        public static void Check(string folder)
        {
            var path = Path.Combine(folder, FileName);
            if (File.Exists(path))
            {
                Read(path);
            }
        }

        // A key that was copied in can have a mode that lets others read it, and it stays that way. On Unix only.
        internal static bool IsOpenToOthers(string folder)
        {
            var path = Path.Combine(folder, FileName);
            return !OperatingSystem.IsWindows() && File.Exists(path)
                && (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0;
        }

        // An empty file is a damaged one too: a new key in its place would turn away every player who knows the old one.
        private static SecureKey Read(string path)
        {
            try
            {
                return SecureKey.Load(Convert.FromBase64String(File.ReadAllText(path)));
            }
            catch (FormatException e)
            {
                throw new ServerConfigException($"{FileName} can't be read: {e.Message} Put a copy of it back, or delete it to get a new "
                    + "key. The games of players who joined before will then warn that the server's key changed.");
            }
        }
    }
}
