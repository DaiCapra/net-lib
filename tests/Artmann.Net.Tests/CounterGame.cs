namespace Artmann.Net.Tests
{
    // A game with no world: one number. A command adds to it, and every player gets the same updates
    // (the number, when it differs from what was last sent).
    public class CounterGame : INetHostGame, INetClientGame
    {
        public int value;
        public byte[] fingerprint = { 1 };
        public HostSession host;
        public readonly List<string> log = new();

        // Host: what the players' stream last carried, and this frame's update once it is written.
        private int _sent;
        private byte[] _update;
        private bool _hasUpdate;

        public string Version => "1.0";

        public byte[] Fingerprint() => fingerprint;

        public void StartFrame()
        {
            _hasUpdate = false;
        }

        // The others got their update just before, so the stream stands at the number now.
        public byte[] WriteSnapshot(int playerId)
        {
            _sent = value;
            return BitConverter.GetBytes(value);
        }

        public byte[] WriteUpdate(int playerId)
        {
            if (!_hasUpdate)
            {
                _update = value == _sent ? null : BitConverter.GetBytes(value);
                _sent = value;
                _hasUpdate = true;
            }

            return _update;
        }

        public void OnCommand(int playerId, uint request, byte[] command)
        {
            value += command[0];
            log.Add($"command {playerId}");
            host.Reply(playerId, request, Array.Empty<byte>());
        }

        public void OnMessage(int playerId, byte[] message)
        {
            log.Add($"message {playerId}:{message[0]}");
        }

        public bool OnSnapshot(byte[] snapshot)
        {
            value = BitConverter.ToInt32(snapshot);
            log.Add($"snapshot {value}");
            return true;
        }

        public void OnUpdate(byte[] update)
        {
            value = BitConverter.ToInt32(update);
            log.Add($"update {value}");
        }

        public void OnReply(uint request, byte[] reply)
        {
            log.Add($"reply {request}");
        }

        public void OnMessage(byte[] message)
        {
            log.Add($"message {message[0]}");
        }
    }
}
