using System.Net;
using System.Net.Sockets;

namespace Artmann.Net
{
    // What counts as one address for a ban, a cooldown and the limit on waiting links. An IPv6 player has a whole
    // /64 to pick addresses from, so theirs is cut to it. A link-local one (fe80::/10) stays whole: everyone on a LAN
    // shares that /64. An IPv4 address written as IPv6 is the IPv4 one. Anything that is no IP address (a Steam id, a
    // test link's name) is its own key.
    public static class NetAddress
    {
        private const string PrefixSuffix = "/64";
        private const int PrefixBytes = 8;
        private const int DotsInIpv4 = 3;

        // The same for every address a player can move between by themselves, but for link-local ones. A key gives
        // itself back.
        public static string KeyOf(string? address)
        {
            var text = (address ?? "").Trim();
            var isKey = text.EndsWith(PrefixSuffix, StringComparison.Ordinal);
            var ipText = isKey ? text[..^PrefixSuffix.Length] : text;
            if (!LooksLikeIp(ipText) || !IPAddress.TryParse(ipText, out var ip))
            {
                return text;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            if (ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return isKey ? text : ip.ToString();
            }

            var bytes = ip.GetAddressBytes();
            if (ip.IsIPv6LinkLocal && !isKey)
            {
                // Made from the bytes, it has no scope id: that is this machine's number for its own network card.
                return new IPAddress(bytes).ToString();
            }

            Array.Clear(bytes, PrefixBytes, bytes.Length - PrefixBytes);
            return new IPAddress(bytes) + PrefixSuffix;
        }

        // The parser also takes a bare number as an IPv4 address, and a Steam id is one.
        private static bool LooksLikeIp(string text)
        {
            return text.Contains(':') || text.Count(letter => letter == '.') == DotsInIpv4;
        }
    }
}
