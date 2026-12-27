namespace Artmann.Net
{
    // What a hosting game gives its session (HostSession). The world, what changed in it and what players ask
    // for pass as bytes: the session carries them and never reads them. Everything is called on the game's
    // thread, from HostSession.Receive and Update.
    public interface INetHostGame
    {
        // The game's version, for a refused player to read.
        string Version { get; }

        // Equal on two games with the same version and data. A player with another one is refused.
        byte[] Fingerprint();

        // The world, for a player who joins. Called right after a round of updates, in the same frame, and
        // the player's own updates start with the next round.
        byte[] WriteSnapshot(int playerId);

        // What changed since this player's last update. Null for nothing. A throw closes this player's link.
        byte[]? WriteUpdate(int playerId);

        // A player wants something, sent as the game's own bytes. Answer with HostSession.Reply and the same
        // request number, also when the command can't be read. The player id is the connection's, never the
        // client's word. Only from players the world went to, and so is OnMessage. A command sent as a type
        // goes to that type's handler instead (HostSession.OnCommand<T>), and so a game with only those has no
        // need of this one.
        void OnCommand(int playerId, uint request, byte[] command)
        {
        }

        // Anything else a player's game sent as its own bytes (ClientSession.SendMessage). A message sent as a
        // type goes to that type's handler (HostSession.OnMessage<T>).
        void OnMessage(int playerId, byte[] message)
        {
        }
    }
}
