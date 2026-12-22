namespace Artmann.Net
{
    // How much one client may send: frames and bytes that refill over time, with room
    // for a burst (a batch of orders, or frames held back by a network hiccup).
    public class PeerBudget
    {
        public const int FramesPerSecond = 50;
        public const int BurstFrames = 200;
        public const int BytesPerSecond = 256 * 1024;

        // At least one full message (NetProtocol.MaxClientMessageBytes).
        public const int BurstBytes = 2 * 1024 * 1024;

        private float _frames = BurstFrames;
        private float _bytes = BurstBytes;

        public void Refill(float seconds)
        {
            _frames = Math.Min(BurstFrames, _frames + seconds * FramesPerSecond);
            _bytes = Math.Min(BurstBytes, _bytes + seconds * BytesPerSecond);
        }

        // False when the frame is over budget.
        public bool TrySpend(int frameBytes)
        {
            var isAffordable = _frames >= 1f && _bytes >= frameBytes;
            if (!isAffordable)
            {
                return false;
            }

            _frames -= 1f;
            _bytes -= frameBytes;
            return true;
        }
    }
}
