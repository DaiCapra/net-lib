using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // One end of a reliable, ordered message link between host and client.
    public interface ITransport
    {
        // False once either end closed the link or the connection dropped.
        bool IsConnected { get; }

        // The far end's IP address, without the port. The host bans by it.
        string Address { get; }

        void Send(byte[] message);

        // Puts what was sent on the wire now, where the link would otherwise wait for its own timer.
        void Flush()
        {
        }

        // Null message when none is waiting.
        bool TryReceive([NotNullWhen(true)] out byte[]? message);

        // The reason supplied by the far end, when it closed the link deliberately.
        NetDisconnectReason RemoteCloseReason { get; }
        void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown);
    }
}
