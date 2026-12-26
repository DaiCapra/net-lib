using System.Buffers;

namespace Artmann.Net.Replication
{
    // One-off messages from the host to its clients, in the order they were sent.
    public class Channel<T> : Channel
    {
        private readonly Replicator _replicator;
        private readonly Action<T, IBufferWriter<byte>> _write;
        private readonly Func<ReadOnlySpan<byte>, T> _read;
        private readonly ArrayBufferWriter<byte> _bytes = new();

        internal Channel(string name, Replicator replicator, Action<T, IBufferWriter<byte>> write, Func<ReadOnlySpan<byte>, T> read)
            : base(name)
        {
            _replicator = replicator;
            _write = write;
            _read = read;
        }

        // Client: runs during Apply, after the state of the same update.
        public Action<T> Received { get; set; }

        // Host: goes with the next scan's update, to the readers there are now. Dropped with none, so
        // also on a client.
        public void Send(T message)
        {
            if (!_replicator.HasReaders)
            {
                return;
            }

            _bytes.ResetWrittenCount();
            _write(message, _bytes);
            _replicator.Queue(Name, _bytes.WrittenSpan.ToArray());
        }

        internal override void Receive(ReadOnlySpan<byte> message)
        {
            var received = _read(message);
            Received?.Invoke(received);
        }
    }

    public abstract class Channel
    {
        internal Channel(string name)
        {
            Name = name;
        }

        public string Name { get; }

        internal abstract void Receive(ReadOnlySpan<byte> message);
    }
}
