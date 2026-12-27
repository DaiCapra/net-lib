namespace Artmann.Net
{
    // Runs an admin command that a logged-in player sent from the game. The dedicated
    // server implements it; the session only carries the command and the answer.
    public interface INetAdmin
    {
        NetAdminReply Run(int playerId, string command, string argument);

        // The public keys of promoted players (KeyGiven). Whoever has the private key of one can log in.
        IReadOnlyList<byte[]> Keys { get; }

        // The game of a player who was promoted (HostSession.GrantAdmin) made a key pair, and this is the public key:
        // add it to Keys, and keep it for later sessions. It takes the place of the one the player had, which
        // HostSession.AdminKeyOf still gives here. False when it could not be kept: the player keeps the old one. The
        // player's game hears which, and gets the private key only after a true.
        bool KeyGiven(int playerId, byte[] publicKey);
    }

    public struct NetAdminReply
    {
        public bool ok;
        public string message;
    }
}
