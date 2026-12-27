using MessagePack;

namespace Artmann.Net
{
    // Bumped whenever the session's message shapes or the UDP framing (ChannelStripes) change. Host and
    // client must match. What the game sends inside them is the game's to version, in its fingerprint.
    public static class NetProtocol
    {
        public const int Version = 20;

        // The rest are the defaults of NetLimits.

        // How long a silent link lives before it counts as dropped. Long, so a flaky network can
        // recover while the client shows "Waiting for host"; the player drops the host, not this.
        public const int DisconnectTimeoutMs = 30000;

        // The largest message a host takes from a client (a command, a game message). Clients
        // aren't trusted, so this stays small; a bigger one closes the client's link.
        public const int MaxClientMessageBytes = 1024 * 1024;

        // The largest message a client takes from its host (a world update). The client trusts
        // the host's world anyway; this only stops a broken host running it out of memory.
        public const int MaxHostMessageBytes = 256 * 1024 * 1024;
    }

    // First byte of every message on the link. Numbers are never used again: 9 to 11 and 16 were
    // messages that are the game's own now (Message).
    public enum NetMessageKind : byte
    {
        Hello = 1,
        Welcome = 2,
        Refused = 3,
        SnapshotPart = 4,

        // Host to client: what changed, as the game's bytes with nothing around them.
        Update = 5,
        Command = 6,
        Reply = 7,
        Players = 8,

        // Host to client, first message: what the client's password proof is made from.
        Challenge = 12,

        // Host to lobby players: the game's lobby state, as the game's own bytes.
        Lobby = 13,

        // Host to client: waiting for a world upload slot.
        SnapshotQueued = 14,

        // Client to host: total snapshot bytes received, including the final acknowledgement.
        SnapshotProgress = 15,

        // Client to host: wants to log in as admin. Host to client: AdminChallenge, a
        // ChallengeMessage with a fresh nonce, so a recorded proof can't be sent again.
        AdminChallengeRequest = 17,
        AdminChallenge = 18,

        // Client to host: the proof of the admin password or of a key. Host to client: AdminState.
        AdminLogin = 19,
        AdminState = 20,

        // Client to host: an admin command. Host to client: what it did.
        AdminCommand = 21,
        AdminReply = 22,

        // Either way: the game's own bytes with nothing around them.
        Message = 23,

        // Host to client, in place of an update with nothing in it: the host is still there.
        Idle = 24,

        // Either way: the game's own message sent as one of its types, under the type's name.
        Typed = 25,

        // Client to host: the public key that an AdminState asked for. Host to client: whether it was stored.
        AdminKey = 26,
        AdminKeyAnswer = 27,
    }

    public enum NetRefusal
    {
        None = 0,
        WrongPassword = 1,
        Full = 2,
        VersionMismatch = 3,
        Banned = 4,
    }

    // MessagePack keys are append-only; never renumber. Enums go as ints.

    // Host to client, as soon as the link is up.
    [MessagePackObject]
    public class ChallengeMessage
    {
        // Random per link, and always as long (PasswordProof.IsNonce).
        [Key(0)] public byte[] nonce;

        // Random per hosted session.
        [Key(1)] public byte[] salt;
    }

    // Client to host, in answer to the challenge. The password itself is never sent.
    [MessagePackObject]
    public class HelloMessage
    {
        [Key(0)] public int protocol;
        [Key(1)] public string name;
        [Key(2)] public string color;

        // PasswordProof of the challenge. Unread when the host has no password.
        [Key(3)] public byte[] proof;

        // The client game's fingerprint (INetClientGame.Fingerprint). The session fills it in.
        [Key(4)] public byte[] fingerprint;
    }

    [MessagePackObject]
    public class WelcomeMessage
    {
        [Key(0)] public int playerId;
        [Key(1)] public List<NetPlayer> players = new();

        // The host hasn't started the game: the world comes later, with StartGame.
        [Key(2)] public bool inLobby;

        // Players can log in as admin: the host has an admin password, or promoted players whose keys it takes.
        [Key(3)] public bool hasAdmin;
    }

    // What the host shows in its lobby. The session never reads it.
    [MessagePackObject]
    public class LobbyMessage
    {
        [Key(0)] public byte[] state;
    }

    [MessagePackObject]
    public class RefusedMessage
    {
        [Key(0)] public int reason;

        // The host's game version, so a player sees which one to get.
        [Key(1)] public string version;
    }

    // The join snapshot in parts, so the client can show download progress.
    [MessagePackObject]
    public class SnapshotPartMessage
    {
        [Key(0)] public int index;
        [Key(1)] public int count;
        [Key(2)] public int totalBytes;
        [Key(3)] public byte[] bytes;
    }

    // A command as the game's bytes. The client numbers its requests, and the number travels beside the
    // command, so the host can answer one it can't read.
    [MessagePackObject]
    public class CommandMessage
    {
        [Key(0)] public uint request;
        [Key(1)] public byte[] bytes;

        // The name of the command's type when it was sent as one (ClientSession.Send<T>): the bytes are the
        // codec's, and the host gives the command to that type's handler. Null for the game's own bytes.
        [Key(2)] public string type;
    }

    // The host game's answer to the command sent as this request.
    [MessagePackObject]
    public class ReplyMessage
    {
        [Key(0)] public uint request;
        [Key(1)] public byte[] bytes;
    }

    // The game's own message sent as one of its types: the type's name and the codec's bytes.
    [MessagePackObject]
    public class TypedMessage
    {
        [Key(0)] public string type;
        [Key(1)] public byte[] bytes;
    }

    [MessagePackObject]
    public class PlayersMessage
    {
        [Key(0)] public List<NetPlayer> players = new();
    }

    [MessagePackObject]
    public class NetPlayer
    {
        [Key(0)] public int id;
        [Key(1)] public string name;
        [Key(2)] public string color;
        [Key(3)] public bool isHost;
        [Key(4)] public bool isAdmin;
    }

    [MessagePackObject]
    public class AdminLoginMessage
    {
        // Of the typed password, or a signature by the key.
        [Key(0)] public byte[] proof;

        // The proof is a signature by the key of a promoted player, not of the typed password. The host checks it
        // against publicKey only, and that one must be among the keys it has.
        [Key(1)] public bool isKey;
        [Key(2)] public byte[] publicKey;
    }

    [MessagePackObject]
    public class AdminStateMessage
    {
        [Key(0)] public bool isAdmin;

        // Key 1 was a secret for the player to log in with. The player's game makes its own now.

        // The answer to the player's AdminLogin. Not set when the host promoted or demoted by itself.
        [Key(2)] public bool isLoginAnswer;

        // Not 0 when the server promoted this player: make a key pair, and answer with the public key and this number.
        [Key(3)] public int keyAsk;
    }

    [MessagePackObject]
    public class AdminKeyMessage
    {
        // The AdminState's: a key made for an earlier promotion is not the one the player's game keeps.
        [Key(0)] public int ask;
        [Key(1)] public byte[] publicKey;
    }

    [MessagePackObject]
    public class AdminKeyAnswerMessage
    {
        // The AdminKey's.
        [Key(0)] public int ask;

        // The key logs the player in from now on, in place of an older one. If not, the older one still does.
        [Key(1)] public bool isStored;
    }

    [MessagePackObject]
    public class AdminCommandMessage
    {
        [Key(0)] public string command;
        [Key(1)] public string argument;
    }

    [MessagePackObject]
    public class AdminReplyMessage
    {
        [Key(0)] public bool ok;
        [Key(1)] public string message;
    }
}
