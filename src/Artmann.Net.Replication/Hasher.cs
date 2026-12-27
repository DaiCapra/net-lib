using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Artmann.Net.Replication
{
    // SipHash-1-3, 64 bits, with a key made anew in each process. Two contents with the same hash count as
    // unchanged, so a player who writes some of the content must not be able to work out such a pair.
    // The hash is never sent or stored.
    internal static class Hasher
    {
        private const int WordBytes = sizeof(ulong);
        private const int FinalRounds = 3;

        private static readonly ulong Key0 = NewKey();
        private static readonly ulong Key1 = NewKey();

        public static ulong Hash(ReadOnlySpan<byte> bytes) => Hash(bytes, Key0, Key1);

        // The constants are SipHash's own.
        internal static ulong Hash(ReadOnlySpan<byte> bytes, ulong key0, ulong key1)
        {
            var v0 = key0 ^ 0x736f6d6570736575;
            var v1 = key1 ^ 0x646f72616e646f6d;
            var v2 = key0 ^ 0x6c7967656e657261;
            var v3 = key1 ^ 0x7465646279746573;

            // The last word is the bytes left over, with the length in its top byte.
            var last = (ulong)bytes.Length << 56;
            while (bytes.Length >= WordBytes)
            {
                var word = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
                v3 ^= word;
                Round(ref v0, ref v1, ref v2, ref v3);
                v0 ^= word;
                bytes = bytes[WordBytes..];
            }

            for (var i = 0; i < bytes.Length; i++)
            {
                last |= (ulong)bytes[i] << (8 * i);
            }

            v3 ^= last;
            Round(ref v0, ref v1, ref v2, ref v3);
            v0 ^= last;

            v2 ^= 0xff;
            for (var i = 0; i < FinalRounds; i++)
            {
                Round(ref v0, ref v1, ref v2, ref v3);
            }

            return v0 ^ v1 ^ v2 ^ v3;
        }

        private static void Round(ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3)
        {
            v0 += v1;
            v2 += v3;
            v1 = BitOperations.RotateLeft(v1, 13) ^ v0;
            v3 = BitOperations.RotateLeft(v3, 16) ^ v2;
            v0 = BitOperations.RotateLeft(v0, 32);
            v2 += v1;
            v0 += v3;
            v1 = BitOperations.RotateLeft(v1, 17) ^ v2;
            v3 = BitOperations.RotateLeft(v3, 21) ^ v0;
            v2 = BitOperations.RotateLeft(v2, 32);
        }

        private static ulong NewKey()
        {
            return BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(WordBytes));
        }
    }
}
