using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net
{
    // Proves a client knows the host's password without sending it, or has the private key of a promoted admin. The
    // host sends a random nonce (and the session's salt); the client answers with an HMAC keyed by the stretched
    // password, or with a signature. What either is made of: the text for its purpose, the nonce, and the link's
    // ChannelBinding when it is encrypted. So an answer is useless for another purpose, on another link, and to
    // someone between the two ends.
    public class PasswordProof
    {
        private const int RandomBytes = 16;

        // Slows guessing a password from a recorded handshake.
        private const int KeyIterations = 100000;
        private const int KeyBytes = 32;

        // P-256's r and s, 32 bytes each.
        private const int SignatureBytes = 64;

        // The number goes up when what is proven changes.
        private static readonly byte[] JoinContext = "Artmann.Net join 2"u8.ToArray();
        private static readonly byte[] AdminPasswordContext = "Artmann.Net admin password 2"u8.ToArray();
        private static readonly byte[] AdminKeyContext = "Artmann.Net admin key 2"u8.ToArray();

        public byte[] NewRandom()
        {
            return RandomNumberGenerator.GetBytes(RandomBytes);
        }

        // As long as every host makes them. A client answers no other: what it proves is not the far end's to choose.
        public bool IsNonce(byte[] nonce)
        {
            return nonce?.Length == RandomBytes;
        }

        public byte[] KeyOf(string password, byte[] salt)
        {
            var text = Encoding.UTF8.GetBytes(password ?? "");
            return Rfc2898DeriveBytes.Pbkdf2(text, salt, KeyIterations, HashAlgorithmName.SHA256, KeyBytes);
        }

        // Another key than the join password's, even when both passwords are the same.
        public byte[] AdminKeyOf(string password, byte[] salt)
        {
            return KeyOf("admin:" + password, salt);
        }

        // binding: the ChannelBinding of the prover's or checker's own link.
        public byte[] JoinProofOf(byte[] key, byte[] nonce, byte[]? binding)
        {
            return HMACSHA256.HashData(key, Challenged(JoinContext, nonce, binding));
        }

        public byte[] AdminProofOf(byte[] key, byte[] nonce, byte[]? binding)
        {
            return HMACSHA256.HashData(key, Challenged(AdminPasswordContext, nonce, binding));
        }

        // Same time whatever differs, so the reply time tells a guesser nothing.
        public bool Matches(byte[] proof, byte[] expected)
        {
            return proof != null && expected != null && CryptographicOperations.FixedTimeEquals(proof, expected);
        }

        // For a promoted admin, on their own machine. The private key is PKCS#8, the public one the uncompressed point
        // of P-256: 4, x and y, 65 bytes.
        public (byte[] privateKey, byte[] publicKey) NewAdminKeys()
        {
            using var pair = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return (pair.ExportPkcs8PrivateKey(), PublicKeyOf(pair));
        }

        public bool IsPublicKey(byte[] key)
        {
            return P256.IsPublicKey(key);
        }

        // False for bytes that are no private key of NewAdminKeys, such as a key an older version stored.
        public bool TrySignAdmin(byte[] privateKey, byte[] nonce, byte[]? binding, out byte[] publicKey, out byte[] signature)
        {
            publicKey = null;
            signature = null;
            try
            {
                using var pair = ECDsa.Create();
                pair.ImportPkcs8PrivateKey(privateKey, out var read);
                if (read != privateKey.Length || pair.KeySize != P256.CoordinateBytes * 8)
                {
                    return false;
                }

                var own = PublicKeyOf(pair);
                if (!IsPublicKey(own))
                {
                    return false;
                }

                signature = pair.SignData(Challenged(AdminKeyContext, nonce, binding), HashAlgorithmName.SHA256);
                publicKey = own;
                return true;
            }
            catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
            {
                return false;
            }
        }

        public bool IsSignedByAdmin(byte[] publicKey, byte[] signature, byte[] nonce, byte[]? binding)
        {
            if (signature?.Length != SignatureBytes || !IsPublicKey(publicKey))
            {
                return false;
            }

            try
            {
                using var key = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = publicKey[1..(1 + P256.CoordinateBytes)], Y = publicKey[(1 + P256.CoordinateBytes)..] },
                });
                return key.VerifyData(Challenged(AdminKeyContext, nonce, binding), signature, HashAlgorithmName.SHA256);
            }
            catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
            {
                return false;
            }
        }

        // The nonce has one length and the binding is all there or not at all, so no two of these read the same.
        private static byte[] Challenged(byte[] context, byte[] nonce, byte[]? binding)
        {
            return [.. context, .. nonce, .. binding ?? []];
        }

        private static byte[] PublicKeyOf(ECDsa pair)
        {
            var point = pair.ExportParameters(includePrivateParameters: false).Q;
            return [4, .. point.X, .. point.Y];
        }
    }
}
