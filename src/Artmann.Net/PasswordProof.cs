using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net
{
    // Proves a client knows the host's password without sending it. The host sends a
    // random nonce (and the session's salt); the client answers with an HMAC of the nonce,
    // keyed by the stretched password. A recorded answer is useless on another link.
    public class PasswordProof
    {
        public const int RandomBytes = 16;

        // Slows guessing a password from a recorded handshake.
        private const int KeyIterations = 100000;
        private const int KeyBytes = 32;

        public byte[] NewRandom()
        {
            var bytes = new byte[RandomBytes];
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);
            return bytes;
        }

        // A key the server hands a promoted admin; as strong as a stretched password's.
        public byte[] NewAdminKey()
        {
            var bytes = new byte[KeyBytes];
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);
            return bytes;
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
            using var hmac = new HMACSHA256(key);
            return hmac.ComputeHash(nonce);
        }

        // Same time whatever differs, so the reply time tells a guesser nothing.
        public bool Matches(byte[] proof, byte[] expected)
        {
            if (proof == null || expected == null || proof.Length != expected.Length)
            {
                return false;
            }

            var difference = 0;
            for (var i = 0; i < proof.Length; i++)
            {
                difference |= proof[i] ^ expected[i];
            }

            return difference == 0;
        }
    }
}
