using System.Collections.Generic;

namespace Artmann.Net
{
    // Runs an admin command that a logged-in player sent from the game. The dedicated
    // server implements it; the session only carries the command and the answer.
    public interface INetAdmin
    {
        NetAdminReply Run(int playerId, string command, string argument);

        // Keys handed to promoted players (HostSession.GrantAdmin). One of them logs a player in.
        IReadOnlyList<byte[]> Keys { get; }
    }

    public struct NetAdminReply
    {
        public bool ok;
        public string message;
    }
}
