namespace Artmann.Net.LiteNet
{
    // Tells when a player has stopped taking what is sent, from how many packets wait. A slow line still takes some.
    public class SendWatch
    {
        public const int StallMs = 60 * 1000;

        private readonly long _maxQueued;
        private long _queued;

        // When fewer waited than before, or none.
        private long _movedAt;

        public SendWatch(long maxQueued)
        {
            _maxQueued = maxQueued;
        }

        // Before a send and once per poll. True when nothing was taken for StallMs, or too much waits.
        public bool Look(long queued, long nowMs)
        {
            if (queued == 0 || queued < _queued)
            {
                _movedAt = nowMs;
            }

            _queued = queued;
            return queued > _maxQueued || nowMs - _movedAt > StallMs;
        }

        // After a send: what it added is no sign either way.
        public void Sent(long queued)
        {
            _queued = queued;
        }
    }
}
