using System.Collections.Concurrent;

namespace Artmann.Net.Server
{
    // Brings awaited work (a save's file read) back to the thread that runs the game. Install it on
    // that thread before anything awaits.
    public class MainThread : SynchronizationContext, IDisposable
    {
        private const int IdleMs = 1;

        private readonly ConcurrentQueue<(SendOrPostCallback callback, object state)> _queue = new();
        private SynchronizationContext _previous;
        private bool _disposed;

        // Again on the same thread does nothing: a server's game may have installed it already.
        public void Install()
        {
            if (Current != this)
            {
                _previous = Current;
                SetSynchronizationContext(this);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            if (Current == this)
            {
                var previous = _previous;
                while (previous is MainThread thread && thread._disposed)
                {
                    previous = thread._previous;
                }
                SetSynchronizationContext(previous);
            }
        }

        public override void Post(SendOrPostCallback callback, object state)
        {
            _queue.Enqueue((callback, state));
        }

        // Runs what came in since the last call.
        public void Pump()
        {
            while (_queue.TryDequeue(out var work))
            {
                work.callback(work.state);
            }
        }

        // Runs the queue until the task is done, then returns its result or throws its error.
        public T Wait<T>(Task<T> task)
        {
            while (!task.IsCompleted)
            {
                Pump();
                Thread.Sleep(IdleMs);
            }

            return task.GetAwaiter().GetResult();
        }
    }
}
