namespace Artmann.Net
{
    // The addresses a host refuses. The game keeps them, so they last between sessions. The host passes an address
    // as NetAddress.KeyOf gives it: an IPv6 one is cut to its /64 ("2001:db8:1:2::/64"), unless it is link-local.
    // Compare it with the KeyOf of an address that came from elsewhere, such as one typed in.
    public interface INetBans
    {
        bool IsBanned(string address);

        // Adds the address once.
        void Ban(string address);
    }
}
