using System.Collections.Concurrent;

namespace Artmann.Net.Server
{
    // Brings awaited work (a save's file read) back to the thread that runs the game. Install it on
    // that thread before anything awaits.
    public class MainThread : SynchronizationContext, IDisposable
    {
        private const int IdleMs = 1;

        private readonly ConcurrentQueue<Work> _queue = new();
        private SynchronizationContext _previous;
        private bool _disposed;

        public void Install()
        {
            _previous = Current;
            SetSynchronizationContext(this);
        }

        // For a server whose game may have installed it already.
        public void InstallOnce()
        {
            if (Current != this)
            {
                Install();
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
            _queue.Enqueue(new Work { callback = callback, state = state });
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

        private struct Work
        {
            public SendOrPostCallback callback;
            public object state;
        }
    }
}
