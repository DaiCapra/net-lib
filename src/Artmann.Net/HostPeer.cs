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

        // Set in this frame: its seconds are from before, and don't count.
        public bool isCloseInNew = true;

        // The public key of this admin. Null without one: not an admin, or one by the password.
        public byte[] adminKey;

        // The number of the last promotion that asked for a key, and whether its answer is still to come.
        public int keyAsk;
        public bool isKeyAsked;

        // The world went to this player, or was tried: updates follow.
        public bool hasWorld;
        public int snapshotBytes;
        public int snapshotReceived;
        public bool hasNewProgress;
        public float snapshotIdleSeconds;
        public float snapshotSeconds;
        public float snapshotNoticeIn;

        public HostPeer(ITransport link, NetLimits limits)
        {
            this.link = link;
            budget = new PeerBudget(limits);
            closeIn = limits.helloDeadlineSeconds;
        }

        // What the limits and the bans go by.
        public string AddressKey => NetAddress.KeyOf(link.Address);

        public bool IsJoined => player != null && link.IsConnected;

        public bool IsUploading => snapshotReceived < snapshotBytes;
    }
}
