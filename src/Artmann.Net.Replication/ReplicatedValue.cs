namespace Artmann.Net.Replication
{
    // A value declared with AddValue.
    public class ReplicatedValue
    {
        private bool _isSignaled = true;

        internal ReplicatedValue()
        {
        }

        // Host: the next scan writes the value to compare it, whatever its hash says.
        public void Signal()
        {
            _isSignaled = true;
        }

        internal bool TakeSignal()
        {
            var isSignaled = _isSignaled;
            _isSignaled = false;
            return isSignaled;
        }
    }
}
