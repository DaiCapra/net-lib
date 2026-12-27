namespace Artmann.Net.Tests
{
    // A link that keeps a copy of what goes through it, and can say it is another connection.
    public class WireLink : ITransport
    {
        public readonly List<byte[]> sent = new();
        public readonly List<byte[]> received = new();
        public Func<byte[], byte[]> change = message => message;
        public Func<byte[]> binding;

        private readonly ITransport _inner;

        public WireLink(ITransport inner)
        {
            _inner = inner;
            binding = () => inner.ChannelBinding;
        }

        public bool IsConnected => _inner.IsConnected;
        public string Address => _inner.Address;
        public NetDisconnectReason RemoteCloseReason => _inner.RemoteCloseReason;
        public byte[] ChannelBinding => binding();

        public void Send(byte[] message)
        {
            sent.Add(message);
            _inner.Send(message);
        }

        public bool TryReceive(out byte[] message)
        {
            if (!_inner.TryReceive(out message))
            {
                return false;
            }

            message = change(message);
            received.Add(message);
            return true;
        }

        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            _inner.Close(reason);
        }
    }
}
