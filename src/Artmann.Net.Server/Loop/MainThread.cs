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
        private int _threadId;

        // Again on the same thread does nothing: a server's game may have installed it already.
        public void Install()
        {
            _threadId = Environment.CurrentManagedThreadId;
            if (Current != this)
            {
                _previous = Current;
                SetSynchronizationContext(this);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Uninstall();
        }

        // Gives the thread back what it had before Install. Does nothing when this isn't the current one.
        public void Uninstall()
        {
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

        // Only from the main thread. Another would wait for a frame, forever once the server stopped.
        public override void Send(SendOrPostCallback callback, object state)
        {
            if (Environment.CurrentManagedThreadId != _threadId)
            {
                throw new NotSupportedException("Use Post to run work on the main thread.");
            }

            callback(state);
        }

        // Runs what came in since the last call. What that queues waits for the next one: work that queues itself
        // again (Task.Yield in a loop) would never let go.
        public void Pump()
        {
            for (var left = _queue.Count; left > 0 && _queue.TryDequeue(out var work); left--)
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
