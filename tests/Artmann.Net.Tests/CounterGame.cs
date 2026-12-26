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

        // Told the name of each call from the session before it runs, so a test can do something in the middle of one.
        public Action<string> called = _ => { };

        // Client: what OnSnapshot and OnUpdate do next.
        public bool failsSnapshots;
        public bool failsUpdates;
        public bool throwsOnUpdates;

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
            called(nameof(WriteSnapshot));
            _sent = value;
            return BitConverter.GetBytes(value);
        }

        public byte[] WriteUpdate(int playerId)
        {
            called(nameof(WriteUpdate));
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
            called(nameof(OnCommand));
            value += command[0];
            log.Add($"command {playerId}");
            host.Reply(playerId, request, Array.Empty<byte>());
        }

        public void OnMessage(int playerId, byte[] message)
        {
            called(nameof(OnMessage));
            log.Add($"message {playerId}:{message[0]}");
        }

        public bool OnSnapshot(byte[] snapshot)
        {
            called(nameof(OnSnapshot));
            if (failsSnapshots)
            {
                return false;
            }

            value = BitConverter.ToInt32(snapshot);
            log.Add($"snapshot {value}");
            return true;
        }

        public bool OnUpdate(byte[] update)
        {
            called(nameof(OnUpdate));
            if (throwsOnUpdates)
            {
                throw new InvalidOperationException("No such row.");
            }

            if (failsUpdates)
            {
                return false;
            }

            value = BitConverter.ToInt32(update);
            log.Add($"update {value}");
            return true;
        }

        public void OnReply(uint request, byte[] reply)
        {
            called(nameof(OnReply));
            log.Add($"reply {request}");
        }

        public void OnMessage(byte[] message)
        {
            called(nameof(OnMessage));
            log.Add($"message {message[0]}");
        }
    }
}
