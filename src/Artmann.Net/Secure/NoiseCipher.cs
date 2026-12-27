using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Artmann.Net
{
    // Noise's CipherState (5.1), for one direction: an AES-256-GCM key, and the counter that is the next
    // message's nonce. Neither is sent: messages arrive whole and in order, so both ends count alike.
    // A cipher text is as long as its plain text, plus the tag at its end.
    internal sealed class NoiseCipher : IDisposable
    {
        public const int KeyBytes = 32;
        public const int TagBytes = 16;

        private const int NonceBytes = 12;

        // Four zero bytes, then the counter.
        private const int CounterOffset = 4;

        private readonly AesGcm _aes;
        private ulong _counter;

        public NoiseCipher(ReadOnlySpan<byte> key)
        {
            _aes = new AesGcm(key, TagBytes);
        }

        // False once every number is used: the same one twice under a key would give the key's secrets away.
        public bool TryEncrypt(ReadOnlySpan<byte> associated, ReadOnlySpan<byte> plain, Span<byte> cipher)
        {
            Span<byte> nonce = stackalloc byte[NonceBytes];
            if (!TryWriteNonce(nonce))
            {
                return false;
            }

            _counter++;
            _aes.Encrypt(nonce, plain, cipher[..plain.Length], cipher[plain.Length..], associated);
            return true;
        }

        // False for bytes the far end didn't write as its next message. plain is TagBytes shorter than cipher.
        public bool TryDecrypt(ReadOnlySpan<byte> associated, ReadOnlySpan<byte> cipher, Span<byte> plain)
        {
            Span<byte> nonce = stackalloc byte[NonceBytes];
            if (!TryWriteNonce(nonce))
            {
                return false;
            }

            try
            {
                _aes.Decrypt(nonce, cipher[..plain.Length], cipher[plain.Length..], plain, associated);
            }
            catch (AuthenticationTagMismatchException)
            {
                return false;
            }

            _counter++;
            return true;
        }

        public void Dispose()
        {
            _aes.Dispose();
        }

        // Noise keeps the last number for itself.
        private bool TryWriteNonce(Span<byte> nonce)
        {
            nonce.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(nonce[CounterOffset..], _counter);
            return _counter != ulong.MaxValue;
        }
    }
}
