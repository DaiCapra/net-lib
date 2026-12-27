using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;

namespace Artmann.Net
{
    // Public keys on the curve NIST P-256, and the secret two of them share. On the wire a public key is the
    // uncompressed point: 4, then x and y with their highest byte first.
    internal static class P256
    {
        public const int CoordinateBytes = 32;
        public const int PublicKeyBytes = 1 + 2 * CoordinateBytes;

        private const byte Uncompressed = 4;

        // The curve is y² = x³ - 3x + B, modulo Prime.
        private static readonly BigInteger Prime = Hex("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
        private static readonly BigInteger B = Hex("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B");

        public static ECDiffieHellman NewKeyPair()
        {
            return ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        }

        public static byte[] PublicKeyOf(ECDiffieHellman pair)
        {
            var point = pair.ExportParameters(includePrivateParameters: false).Q;
            var key = new byte[PublicKeyBytes];
            key[0] = Uncompressed;
            point.X.CopyTo(key, 1);
            point.Y.CopyTo(key, 1 + CoordinateBytes);
            return key;
        }

        // The far end's key, to agree with. Null for bytes that are no point of the curve: agreeing on one off it
        // can give our private key away, and not every platform's import looks.
        public static ECDiffieHellman? Import(ReadOnlySpan<byte> key)
        {
            if (!IsPublicKey(key))
            {
                return null;
            }

            return ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = XOf(key).ToArray(), Y = YOf(key).ToArray() },
            });
        }

        public static bool IsPublicKey(ReadOnlySpan<byte> key)
        {
            return key.Length == PublicKeyBytes && key[0] == Uncompressed && IsOnCurve(XOf(key), YOf(key));
        }

        private static ReadOnlySpan<byte> XOf(ReadOnlySpan<byte> key)
        {
            return key.Slice(1, CoordinateBytes);
        }

        private static ReadOnlySpan<byte> YOf(ReadOnlySpan<byte> key)
        {
            return key[(1 + CoordinateBytes)..];
        }

        // Every point of this curve but infinity, which has no such encoding, is a good key.
        private static bool IsOnCurve(ReadOnlySpan<byte> xBytes, ReadOnlySpan<byte> yBytes)
        {
            var x = new BigInteger(xBytes, isUnsigned: true, isBigEndian: true);
            var y = new BigInteger(yBytes, isUnsigned: true, isBigEndian: true);
            return x < Prime && y < Prime && (y * y - (x * x * x - 3 * x + B)) % Prime == 0;
        }

        // The zero in front keeps it from being read as negative.
        private static BigInteger Hex(string digits)
        {
            return BigInteger.Parse("0" + digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
    }
}
