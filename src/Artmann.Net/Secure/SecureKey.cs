using System.Security.Cryptography;

namespace Artmann.Net
{
    // A server's long-term identity: players' games store its public key when they first connect, and take no
    // other from then on. So the server keeps it for good (PrivateKey, Load).
    public sealed class SecureKey
    {
        // The secret number, then the public key: that tells a damaged file from a key.
        private const int SecretBytes = 32;
        private const int PrivateKeyBytes = SecretBytes + P256.PublicKeyBytes;

        private const int FingerprintBytes = 8;

        private readonly byte[] _publicKey;

        private SecureKey(ECDiffieHellman pair)
        {
            Pair = pair;
            _publicKey = P256.PublicKeyOf(pair);
        }

        // What clients pin. The same bytes as on the wire.
        public byte[] PublicKey => (byte[])_publicKey.Clone();

        // To store, and to keep secret: whoever has it can pass for this server.
        public byte[] PrivateKey
        {
            get
            {
                var secret = Pair.ExportParameters(includePrivateParameters: true).D;
                var key = new byte[PrivateKeyBytes];
                secret.CopyTo(key, 0);
                _publicKey.CopyTo(key, SecretBytes);
                CryptographicOperations.ZeroMemory(secret);
                return key;
            }
        }

        // Of PublicKey.
        public string Fingerprint => FingerprintOf(_publicKey);

        internal ECDiffieHellman Pair { get; }

        public static SecureKey Create()
        {
            return new SecureKey(P256.NewKeyPair());
        }

        // A public key in 16 digits, for people to compare: the server logs its own, and a game can show the one it
        // got. Too short to check a key by; compare the keys for that.
        public static string FingerprintOf(byte[] publicKey)
        {
            return Convert.ToHexStringLower(SHA256.HashData(publicKey).AsSpan(0, FingerprintBytes));
        }

        // Throws FormatException for bytes that PrivateKey didn't give.
        public static SecureKey Load(byte[] privateKey)
        {
            if (privateKey is not { Length: PrivateKeyBytes })
            {
                throw new FormatException($"A server key is {PrivateKeyBytes} bytes.");
            }

            var secret = privateKey[..SecretBytes];
            try
            {
                var key = new SecureKey(ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = secret }));
                if (key._publicKey.AsSpan().SequenceEqual(privateKey.AsSpan(SecretBytes)))
                {
                    return key;
                }

                key.Pair.Dispose();
            }
            catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
            {
                throw new FormatException($"The server key can't be loaded: {e.Message}", e);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }

            throw new FormatException("The server key is damaged.");
        }
    }
}
