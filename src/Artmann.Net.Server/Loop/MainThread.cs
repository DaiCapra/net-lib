using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Artmann.Net.Server
{
    // Brings awaited work (a save's file read) back to the thread that runs the game. Install it on
    // that thread before anything awaits.
    public class MainThread : SynchronizationContext, IDisposable
    {
        private const int IdleMs = 1;

        private readonly ConcurrentQueue<(SendOrPostCallback callback, object state)> _queue = new();

        // Errors of other work that ran inside Wait.
        private readonly Queue<Exception> _failures = new();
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
        // again (Task.Yield in a loop) would never let go. Throws what failed inside a Wait first.
        public void Pump()
        {
            if (TakeFailure() is { } failure)
            {
                ExceptionDispatchInfo.Throw(failure);
            }

            RunQueue();
        }

        // What failed inside a Wait and no Pump has thrown yet, or null.
        internal Exception? TakeFailure()
        {
            return _failures.TryDequeue(out var failure) ? failure : null;
        }

        private void RunQueue()
        {
            for (var left = _queue.Count; left > 0 && _queue.TryDequeue(out var work); left--)
            {
                work.callback(work.state);
            }
        }

        // Runs the queue until the task is done, then returns its result or throws its error. An error of other work
        // must not end the wait, which may be for a save: the next Pump throws it.
        public T Wait<T>(Task<T> task)
        {
            while (!task.IsCompleted)
            {
                try
                {
                    RunQueue();
                }
                catch (Exception e)
                {
                    _failures.Enqueue(e);
                }

                Thread.Sleep(IdleMs);
            }

            return task.GetAwaiter().GetResult();
        }
    }
}
