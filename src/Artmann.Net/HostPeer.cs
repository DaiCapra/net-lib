namespace Artmann.Net
{
    // What the host keeps for one link.
    internal class HostPeer
    {
        public readonly ITransport link;
        public readonly PeerBudget budget;
        public readonly List<ReplyMessage> replies = new();

        // Of the challenge this peer hasn't answered yet: the join's, later an admin login's.
        public byte[] nonce;

        // Null until its hello is accepted.
        public NetPlayer player;
        public bool isRefused;

        // Seconds until a peer that is not a player is closed.
        public float closeIn;

        // The world went to this player, or was tried: updates follow.
        public bool hasWorld;
        public int snapshotBytes;
        public int snapshotReceived;
        public float snapshotIdleSeconds;
        public float snapshotNoticeIn;

        public HostPeer(ITransport link, NetLimits limits)
        {
            this.link = link;
            budget = new PeerBudget(limits);
            closeIn = limits.helloDeadlineSeconds;
        }

        public bool IsJoined => player != null && link.IsConnected;

        public bool IsUploading => snapshotReceived < snapshotBytes;
    }
}
