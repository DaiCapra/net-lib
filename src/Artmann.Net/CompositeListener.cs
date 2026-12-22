using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // Several listeners as one, so a host can take players over UDP and Steam at once.
    public class CompositeListener : INetListener
    {
        private readonly List<INetListener> _listeners = new();

        public CompositeListener(params INetListener[] listeners)
        {
            _listeners.AddRange(listeners);
        }

        public void Poll()
        {
            foreach (var listener in _listeners)
            {
                listener.Poll();
            }
        }

        public bool TryAccept([NotNullWhen(true)] out ITransport? link)
        {
            foreach (var listener in _listeners)
            {
                if (listener.TryAccept(out link))
                {
                    return true;
                }
            }

            link = null;
            return false;
        }

        public void Flush()
        {
            foreach (var listener in _listeners)
            {
                listener.Flush();
            }
        }

        public void Stop()
        {
            foreach (var listener in _listeners)
            {
                listener.Stop();
            }
        }
    }
}
