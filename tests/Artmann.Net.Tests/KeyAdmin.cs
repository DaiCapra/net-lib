namespace Artmann.Net.Tests
{
    // An admin that takes every key a promoted player gives.
    public class KeyAdmin : INetAdmin
    {
        public readonly List<byte[]> keys = new();
        public readonly List<int> givers = new();

        // Runs inside KeyGiven.
        public Action<int> onKeyGiven = _ => { };
        public bool keepsKeys = true;

        public IReadOnlyList<byte[]> Keys => keys;

        public NetAdminReply Run(int playerId, string command, string argument)
        {
            return default;
        }

        public bool KeyGiven(int playerId, byte[] publicKey)
        {
            givers.Add(playerId);
            onKeyGiven(playerId);
            if (keepsKeys)
            {
                keys.Add(publicKey);
            }

            return keepsKeys;
        }
    }
}
