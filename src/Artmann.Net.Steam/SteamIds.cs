namespace Artmann.Net.Steam
{
    // The Steam ID text format: a player's ID is 17 digits.
    public static class SteamIds
    {
        // Individual accounts in the public universe: 0x0110000100000000 plus the account number.
        private const ulong PlayerBase = 0x0110000100000000UL;
        private const ulong AccountMask = 0xFFFFFFFFUL;

        // Reads a player's Steam ID. False for anything else, an IP address included.
        public static bool TryParse(string text, out ulong steamId)
        {
            var isNumber = ulong.TryParse(text?.Trim(), out steamId);
            var isPlayer = (steamId & ~AccountMask) == PlayerBase && (steamId & AccountMask) != 0;
            if (isNumber && isPlayer)
            {
                return true;
            }

            steamId = 0;
            return false;
        }
    }
}
