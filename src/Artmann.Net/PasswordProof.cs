using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net
{
    // Proves a client knows the host's password without sending it. The host sends a
    // random nonce (and the session's salt); the client answers with an HMAC of the nonce,
    // keyed by the stretched password. A recorded answer is useless on another link.
    public class PasswordProof
    {
        private const int RandomBytes = 16;

        // Slows guessing a password from a recorded handshake.
        private const int KeyIterations = 100000;
        private const int KeyBytes = 32;

        public byte[] NewRandom()
        {
            return RandomNumberGenerator.GetBytes(RandomBytes);
        }

        // A key the server hands a promoted admin; as strong as a stretched password's.
        public byte[] NewAdminKey()
        {
            return RandomNumberGenerator.GetBytes(KeyBytes);
        }

        public byte[] KeyOf(string password, byte[] salt)
        {
            var text = Encoding.UTF8.GetBytes(password ?? "");
            return Rfc2898DeriveBytes.Pbkdf2(text, salt, KeyIterations, HashAlgorithmName.SHA256, KeyBytes);
        }

        // Another key than the join password's, even when both passwords are the same, so a
        // join proof never passes as an admin one.
        public byte[] AdminKeyOf(string password, byte[] salt)
        {
            return KeyOf("admin:" + password, salt);
        }

        public byte[] ProofOf(byte[] key, byte[] nonce)
        {
            return HMACSHA256.HashData(key, nonce);
        }

        // Same time whatever differs, so the reply time tells a guesser nothing.
        public bool Matches(byte[] proof, byte[] expected)
        {
            return proof != null && expected != null && CryptographicOperations.FixedTimeEquals(proof, expected);
        }
    }
}
