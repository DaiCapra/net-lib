namespace Artmann.Net
{
    // Timeouts, sizes and budgets a game can set: the host in NetHostSettings, a client in ClientSession, a
    // UDP link in its constructor. Set them before use. Host and client don't need the same ones, except
    // where noted.
    public class NetLimits
    {
        // Links. See NetProtocol for what these three guard against. The message sizes are what one end takes
        // from the other, so the end that sends must stay under them. A host message counts both as it is sent and
        // once decompressed (NetFrames).
        public int disconnectTimeoutMs = NetProtocol.DisconnectTimeoutMs;
        public int maxClientMessageBytes = NetProtocol.MaxClientMessageBytes;
        public int maxHostMessageBytes = NetProtocol.MaxHostMessageBytes;

        // Host: what one client may send (PeerBudget). burstBytes is at least maxClientMessageBytes, or a
        // message that large closes the client's link.
        public int framesPerSecond = PeerBudget.FramesPerSecond;
        public int burstFrames = PeerBudget.BurstFrames;
        public int bytesPerSecond = PeerBudget.BytesPerSecond;
        public int burstBytes = PeerBudget.BurstBytes;

        // Host: a peer that has not joined in this long is closed.
        public float helloDeadlineSeconds = 10f;

        // Host: a refused client gets this long to read why before the host closes the link.
        // Closing at once can drop the reason on a real network.
        public float refusedGraceSeconds = 2f;

        // Host: after a wrong password, the address is refused without a password check for this long.
        public float wrongPasswordCooldownSeconds = 3f;

        // Host: more peers waiting to join than this, and new links are closed at accept.
        public int maxPendingPeers = 8;

        // Host: one address can't take every waiting slot and keep the others out.
        public int maxPendingPerAddress = 3;

        // Host: longer player names are cut.
        public int maxNameLength = 24;

        // Host: the world goes out in parts of this size, which is how fine the client's progress is. A little
        // under the 64 KB frame of the UDP link: a part that doesn't compress still fits in one frame with its
        // headers. One that spills into a second frame leaves half the link's channels nearly unused.
        public int snapshotPartBytes = 60 * 1024;

        // Host: writing a world is costly, so one address gets no two within this time; a player who comes sooner
        // waits as for an upload slot. Not for a link without an address, or from this machine. 0 turns it off.
        public float snapshotAddressIntervalSeconds = 2f;

        // Host: how often a player waiting for the world hears that they still wait.
        public float snapshotQueueNoticeSeconds = 5f;

        // Host: a download with no progress for this long is closed. Longer than the client's
        // snapshotProgressSeconds.
        public float snapshotIdleTimeoutSeconds = 45f;

        // Host: a download that falls more than snapshotIdleTimeoutSeconds behind this rate is closed, so a
        // client that takes a few bytes at a time can't keep an upload slot. 0 takes any rate.
        public int minSnapshotBytesPerSecond = 32 * 1024;

        // Client: how often it tells the host how much of the world is in.
        public float snapshotProgressSeconds = 1f;

        // Client: a larger world is refused. Host: the links let this much, and some more, wait to be sent.
        public int maxSnapshotBytes = PartAssembly.MaxBytes;

        // Client: a joined host quiet for this long counts as silent (HostSilent). Longer than the host's
        // send interval.
        public float hostSilentAfter = ClientSession.HostSilentAfter;
    }
}
