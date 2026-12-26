using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // The host's side of a transport: hands out a link for each client that connects.
    public interface INetListener
    {
        // Null link when none is waiting.
        bool TryAccept([NotNullWhen(true)] out ITransport? link);

        // Reads the network; call once per frame before TryAccept and the peers' TryReceive.
        void Poll();

        // Puts what was sent to the links on the wire now, where they would otherwise wait for their own timer.
        void Flush()
        {
        }

        void Stop();
    }

    // In-process listener for tests: Connect returns the client's end of a new loopback pair.
    public class LoopbackListener : INetListener
    {
        private readonly Queue<ITransport> _accepted = new();

        public LoopbackTransport Connect()
        {
            LoopbackTransport.CreatePair(out var hostEnd, out var clientEnd);
            _accepted.Enqueue(hostEnd);
            return clientEnd;
        }

        public bool TryAccept([NotNullWhen(true)] out ITransport? link)
        {
            if (_accepted.Count == 0)
            {
                link = null;
                return false;
            }

            link = _accepted.Dequeue();
            return true;
        }

        public void Poll()
        {
        }

        public void Stop()
        {
            while (_accepted.TryDequeue(out var link))
            {
                link.Close();
            }
        }
    }
}
