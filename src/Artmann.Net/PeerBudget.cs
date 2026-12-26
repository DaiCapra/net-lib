namespace Artmann.Net
{
    // How much one client may send: frames and bytes that refill over time, with room
    // for a burst (a batch of orders, or frames held back by a network hiccup).
    public class PeerBudget
    {
        // The defaults of NetLimits.
        public const int FramesPerSecond = 50;
        public const int BurstFrames = 200;
        public const int BytesPerSecond = 256 * 1024;

        // At least one full message (NetProtocol.MaxClientMessageBytes).
        public const int BurstBytes = 2 * 1024 * 1024;

        private readonly NetLimits _limits;
        private float _frames;
        private float _bytes;

        public PeerBudget(NetLimits limits)
        {
            _limits = limits;
            _frames = limits.burstFrames;
            _bytes = limits.burstBytes;
        }

        // Only what was left over is held to the burst: after a long frame of the host's, all that a client
        // sent meanwhile is read at once.
        public void Refill(float seconds)
        {
            _frames = Math.Min(_limits.burstFrames, _frames) + seconds * _limits.framesPerSecond;
            _bytes = Math.Min(_limits.burstBytes, _bytes) + seconds * _limits.bytesPerSecond;
        }

        // False when the frame is over budget.
        public bool TrySpend(int frameBytes)
        {
            if (_frames < 1f || _bytes < frameBytes)
            {
                return false;
            }

            _frames -= 1f;
            _bytes -= frameBytes;
            return true;
        }
    }
}
