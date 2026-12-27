namespace Artmann.Net.Tests
{
    // A loopback listener whose links come from the address a test sets.
    public class AddressListener : INetListener
    {
        public string address = LoopbackTransport.DefaultAddress;

        private readonly Queue<ITransport> _waiting = new();

        public ITransport Connect()
        {
            LoopbackTransport.CreatePair(out var hostEnd, out var clientEnd);
            hostEnd.Address = address;
            _waiting.Enqueue(hostEnd);
            return clientEnd;
        }

        public bool TryAccept(out ITransport link)
        {
            return _waiting.TryDequeue(out link);
        }

        public void Poll()
        {
        }

        public void Stop()
        {
            while (_waiting.TryDequeue(out var link))
            {
                link.Close();
            }
        }
    }
}
