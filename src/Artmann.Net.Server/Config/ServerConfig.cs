namespace Artmann.Net.Server
{
    // server.json. The defaults are what the first run writes, and a server runs well on them. A game with settings of
    // its own adds fields in a class made from this one, and checks them in Check.
    public class ServerConfig
    {
        public string name = "Dedicated Server";
        public int port = 7777;

        // Empty: anyone with the address can join.
        public string password = "";

        // Empty: no admin in the game.
        public string adminPassword = "";

        // Every slot is a player's: a server has no host player.
        public int maxPlayers = 4;
        public int maxWorldUploads = 1;
        public bool pauseWhenEmpty = true;
        public LogConfig log = new();

        // Not a setting: a server on this config got to listen. The config is all that ServerProgram shares with the
        // server the game makes. Internal, so it stays out of the file.
        internal bool wasServerUp;

        // The most maxPlayers can be.
        protected virtual int PlayerLimit => 8;

        // Throws ServerConfigException for a value the server can't run on.
        public virtual void Check()
        {
            ConfigCheck.Text("name", name);
            ConfigCheck.Range("port", port, 1, 65535);
            ConfigCheck.Password("password", password);
            ConfigCheck.Password("adminPassword", adminPassword);
            ConfigCheck.Range("maxPlayers", maxPlayers, 1, PlayerLimit);
            ConfigCheck.Range("maxWorldUploads", maxWorldUploads, 1, 3);
            ConfigCheck.Section("log", log);

            // A number is read as a level too, also one that is none.
            if (!Enum.IsDefined(log.level))
            {
                throw ConfigCheck.Wrong($"log.level is {log.level}, it must be one of {string.Join(", ", Enum.GetNames<ServerLogLevel>())}.");
            }

            ConfigCheck.Range("log.maxFiles", log.maxFiles, 1, 100);
            ConfigCheck.Range("log.maxFileMegabytes", log.maxFileMegabytes, 1, 1000);
        }
    }

    public class LogConfig
    {
        public ServerLogLevel level = ServerLogLevel.Information;
        public int maxFiles = 5;
        public int maxFileMegabytes = 10;
    }

    // The names are those in server.json. Lines below the level are left out.
    public enum ServerLogLevel
    {
        Debug = 0,
        Information = 1,
        Warning = 2,
        Error = 3,
        None = 5,
    }
}
