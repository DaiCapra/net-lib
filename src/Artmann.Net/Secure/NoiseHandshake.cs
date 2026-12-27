using System.Security.Cryptography;

namespace Artmann.Net
{
    // One end of a handshake of the Noise Protocol Framework, revision 34 (noiseprotocol.org), pattern NX:
    //   -> e
    //   <- e, ee, s, es
    // The client is anonymous, the server proves its long-term key. This is Noise's HandshakeState (5.3) with the
    // SymmetricState (5.2) in it, written out for the one pattern; the comments name Noise's steps. Both
    // messages carry an empty payload.
    // P-256 is not one of Noise's own curves (.NET has none of those). So where Noise has one DHLEN, a public
    // key here is 65 bytes, and a shared secret 32: the x of the shared point.
    // What throws is this machine's cryptography (IsCryptoFailure); a bad message gives false.
    internal sealed class NoiseHandshake : IDisposable
    {
        public const int FirstBytes = P256.PublicKeyBytes;
        public const int SecondBytes = P256.PublicKeyBytes + P256.PublicKeyBytes + NoiseCipher.TagBytes + NoiseCipher.TagBytes;

        private const int HashBytes = SHA256.HashSizeInBytes;

        // The number goes up when anything on an encrypted link changes: ends with different ones can't connect.
        private static readonly byte[] Prologue = "Artmann.Net secure link 1"u8.ToArray();
        private static readonly byte[] ProtocolName = "Noise_NX_P256_AESGCM_SHA256"u8.ToArray();

        // Noise's h and ck.
        private readonly byte[] _hash = new byte[HashBytes];
        private readonly byte[] _chain = new byte[HashBytes];

        // Noise's k and n, null while k is empty.
        private NoiseCipher? _cipher;

        // Noise's s, null on the client, and e.
        private readonly SecureKey? _static;
        private ECDiffieHellman? _ephemeral;

        // Initialize. serverKey: null on the client. ephemeral: tests give one; else it is new.
        public NoiseHandshake(SecureKey? serverKey, ECDiffieHellman? ephemeral = null)
        {
            // A name no longer than a hash stands as it is, filled up with zeros.
            ProtocolName.CopyTo(_hash, 0);
            _hash.CopyTo(_chain, 0);
            MixHash(Prologue);
            _static = serverKey;
            _ephemeral = ephemeral;
        }

        // Once done. Noise's h: no two handshakes have the same.
        public byte[] Hash => (byte[])_hash.Clone();

        // Once done: the key the server proved.
        public byte[]? ServerKey { get; private set; }

        // Once done, and the taker's to dispose.
        public NoiseCipher? ToServer { get; private set; }
        public NoiseCipher? ToClient { get; private set; }

        // What .NET throws when the platform's cryptography can't do its part.
        public static bool IsCryptoFailure(Exception e)
        {
            return e is CryptographicException or PlatformNotSupportedException or ArgumentException;
        }

        // Client: -> e
        public byte[] WriteFirst()
        {
            var message = new byte[FirstBytes];
            WriteEphemeral(message);

            // The empty payload: there is no key yet, so it goes as it is.
            MixHash(default);
            return message;
        }

        // Server: reads -> e, and writes <- e, ee, s, es. False when the first message is a bad one.
        public bool TryAnswer(byte[] first, out byte[] second)
        {
            second = null;
            if (first.Length != FirstBytes)
            {
                return false;
            }

            using var remote = P256.Import(first);
            if (remote == null)
            {
                return false;
            }

            MixHash(first);
            MixHash(default);

            var message = new byte[SecondBytes];
            var rest = message.AsSpan();
            WriteEphemeral(Take(ref rest, P256.PublicKeyBytes));
            MixKey(_ephemeral, remote);
            ServerKey = _static.PublicKey;
            var isWritten = EncryptAndHash(ServerKey, Take(ref rest, P256.PublicKeyBytes + NoiseCipher.TagBytes));
            MixKey(_static.Pair, remote);
            isWritten &= EncryptAndHash(default, rest);
            Split();
            second = message;
            return isWritten;
        }

        // Client: reads <- e, ee, s, es. False when it isn't a server's answer to our first message.
        public bool TryFinish(byte[] second)
        {
            if (second.Length != SecondBytes)
            {
                return false;
            }

            var rest = second.AsSpan();
            var remoteKey = Take(ref rest, P256.PublicKeyBytes);
            using var remote = P256.Import(remoteKey);
            if (remote == null)
            {
                return false;
            }

            MixHash(remoteKey);
            MixKey(_ephemeral, remote);
            var serverKey = new byte[P256.PublicKeyBytes];
            if (!DecryptAndHash(Take(ref rest, P256.PublicKeyBytes + NoiseCipher.TagBytes), serverKey))
            {
                return false;
            }

            using var server = P256.Import(serverKey);
            if (server == null)
            {
                return false;
            }

            // Only who has the server's private key gets this right, so the payload's tag proves it.
            MixKey(_ephemeral, server);
            if (!DecryptAndHash(rest, default))
            {
                return false;
            }

            ServerKey = serverKey;
            Split();
            return true;
        }

        public void Dispose()
        {
            _ephemeral?.Dispose();
            _cipher?.Dispose();
            CryptographicOperations.ZeroMemory(_chain);
        }

        private void WriteEphemeral(Span<byte> target)
        {
            _ephemeral ??= P256.NewKeyPair();
            P256.PublicKeyOf(_ephemeral).CopyTo(target);
            MixHash(target);
        }

        private void MixHash(ReadOnlySpan<byte> data)
        {
            Span<byte> joined = stackalloc byte[HashBytes + data.Length];
            _hash.CopyTo(joined);
            data.CopyTo(joined[HashBytes..]);
            SHA256.HashData(joined, _hash);
        }

        // MixKey(DH(own, remote)).
        private void MixKey(ECDiffieHellman own, ECDiffieHellman remote)
        {
            using var remotePublic = remote.PublicKey;
            var shared = own.DeriveRawSecretAgreement(remotePublic);
            Span<byte> key = stackalloc byte[NoiseCipher.KeyBytes];
            Derive(_chain, shared, _chain, key);
            _cipher?.Dispose();
            _cipher = new NoiseCipher(key);
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(key);
        }

        private bool EncryptAndHash(ReadOnlySpan<byte> plain, Span<byte> cipher)
        {
            var isDone = _cipher.TryEncrypt(_hash, plain, cipher);
            MixHash(cipher);
            return isDone;
        }

        private bool DecryptAndHash(ReadOnlySpan<byte> cipher, Span<byte> plain)
        {
            var isDone = _cipher.TryDecrypt(_hash, cipher, plain);
            MixHash(cipher);
            return isDone;
        }

        private void Split()
        {
            Span<byte> toServer = stackalloc byte[NoiseCipher.KeyBytes];
            Span<byte> toClient = stackalloc byte[NoiseCipher.KeyBytes];
            Derive(_chain, default, toServer, toClient);
            ToServer = new NoiseCipher(toServer);
            ToClient = new NoiseCipher(toClient);
            CryptographicOperations.ZeroMemory(toServer);
            CryptographicOperations.ZeroMemory(toClient);
        }

        // Noise's HKDF(ck, input, 2). Written out, since .NET's own fails on some platforms with an empty input,
        // which Split has.
        internal static void Derive(ReadOnlySpan<byte> chain, ReadOnlySpan<byte> input, Span<byte> first, Span<byte> second)
        {
            Span<byte> temp = stackalloc byte[HashBytes];
            HMACSHA256.HashData(chain, input, temp);

            // The first output, then a 2: what the second is made from.
            Span<byte> block = stackalloc byte[HashBytes + 1];
            HMACSHA256.HashData(temp, [1], block);
            block[HashBytes] = 2;
            HMACSHA256.HashData(temp, block, second);
            block[..HashBytes].CopyTo(first);
            CryptographicOperations.ZeroMemory(temp);
            CryptographicOperations.ZeroMemory(block);
        }

        private static Span<byte> Take(ref Span<byte> rest, int length)
        {
            var taken = rest[..length];
            rest = rest[length..];
            return taken;
        }
    }
}
