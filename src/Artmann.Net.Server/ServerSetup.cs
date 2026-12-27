namespace Artmann.Net.Server
{
    // What a server runs on: the game's name and commands, and what its data folder holds.
    public class ServerSetup
    {
        // The game's own word. Connections with another one are turned away, and the CLI finds the server by it.
        public string id = "";

        // The game's own admin commands. IServerGame.Execute runs them.
        public IReadOnlyList<AdminCommand> commands = [];

        // Null: no CLI to the running server.
        public string? folder;

        public ServerConfig config = new();
        public BanFile bans = BanFile.InMemory();
        public AdminFile admins = AdminFile.InMemory();

        // Who the server is to its players: their games remember its public key. Unless one is set, it is made when
        // first asked for, and is for this run only; ServerKeyFile.Load gives the one that lasts.
        public SecureKey key
        {
            get => _key ??= SecureKey.Create();
            set => _key = value;
        }

        private SecureKey? _key;
    }
}
