using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // In-process transport: what one end sends, the other end receives, in order.
    // Closing either end closes both.
    public class LoopbackTransport : ITransport
    {
        private readonly Queue<byte[]> _inbox = new();
        private LoopbackTransport _peer;
        private bool _closed;

        public const string DefaultAddress = "loopback";

        public bool IsConnected => !_closed;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        public string Address { get; set; } = DefaultAddress;

        public static void CreatePair(out LoopbackTransport first, out LoopbackTransport second)
        {
            first = new LoopbackTransport();
            second = new LoopbackTransport();
            first._peer = second;
            second._peer = first;
        }

        public void Send(byte[] message)
        {
            if (!_closed)
            {
                _peer._inbox.Enqueue(message);
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            if (_inbox.Count == 0)
            {
                message = null;
                return false;
            }

            message = _inbox.Dequeue();
            return true;
        }

        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _peer.RemoteCloseReason = reason;
            _peer._closed = true;
        }
    }
}
