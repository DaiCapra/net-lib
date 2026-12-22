namespace Artmann.Net
{
    // The addresses a host refuses. The game keeps them, so they last between sessions.
    public interface INetBans
    {
        bool IsBanned(string address);

        // Adds the address once.
        void Ban(string address);
    }
}
