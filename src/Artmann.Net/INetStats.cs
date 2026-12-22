namespace Artmann.Net
{
    // Live link numbers for the debug overlay.
    public interface INetStats
    {
        long BytesSent { get; }

        long BytesReceived { get; }

        // Round trip in ms; the host reports its worst client. 0 with nobody connected.
        int RoundTripMs { get; }
    }
}
