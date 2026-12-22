namespace Artmann.Net
{
    // What a joining game gives its session (ClientSession). Everything is called on the game's thread, from
    // ClientSession.Update and LoadWorld.
    public interface INetClientGame
    {
        // Equal to the host's (INetHostGame.Fingerprint), or the host refuses this game.
        byte[] Fingerprint();

        // The host's world, from ClientSession.LoadWorld. False when it can't load; the session ends then.
        bool OnSnapshot(byte[] snapshot);

        // What changed on the host, in the order it was sent.
        void OnUpdate(byte[] update);

        // The host's answer to the command sent as this request. It comes after the update with its result.
        void OnReply(uint request, byte[] reply);

        // Anything else the host's game sent (HostSession.Send and SendAll).
        void OnMessage(byte[] message);
    }
}
