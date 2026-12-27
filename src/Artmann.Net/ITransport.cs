using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // One end of a reliable, ordered message link between host and client.
    public interface ITransport
    {
        // False once either end closed the link or the connection dropped.
        bool IsConnected { get; }

        // The far end's IP address, without the port. The host bans and limits by its key (NetAddress.KeyOf).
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

        // Names this encrypted connection: no other has the same bytes, and both ends have them. Not a secret, since
        // anyone who watches the wire can work them out: never a key, and no proof alone. Sign them together with a
        // challenge, and the signature is good on this link only. Null on a link that isn't encrypted, or not yet.
        byte[]? ChannelBinding => null;

        void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown);
    }
}
