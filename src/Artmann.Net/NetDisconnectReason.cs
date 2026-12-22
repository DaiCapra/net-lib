namespace Artmann.Net
{
    public enum NetDisconnectReason : byte
    {
        Unknown,
        Kicked,
        Banned,
        LobbyClosed,
        HostClosed,

        // The game the host started from its lobby couldn't start (its save wouldn't load, or its world wouldn't
        // generate). Appended: an older client shows it as a lost link.
        StartFailed,
    }
}
