using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net.Tests
{
    public class SecureHandshakeTests
    {
        private const int PublicKeyBytes = 65;
        private const int FirstBytes = PublicKeyBytes;
        private const int SecondBytes = 2 * PublicKeyBytes + 32;
        private const string Prologue = "Artmann.Net secure link 1";

        private SecureKey _key;
        private LoopbackListener _loopback;
        private SecureListener _listener;

        [SetUp]
        public void Listen()
        {
            _key = SecureKey.Create();
            _loopback = new LoopbackListener();
            _listener = new SecureListener(_loopback, _key);
        }

        // What a separate program (Python, with its own curve, AES-GCM and HKDF) makes of these keys. The one-time
        // ones and their shared secret are RFC 5903's.
        [Test]
        public void Handshake_With_Known_Keys_Gives_Known_Bytes()
        {
            var key = SecureKey.Load(Hex("C940F0A9A55A6CB038CFAD78A871696DD9D41CBF4E4878DE2DBA19300C0BAD96"
                + "0463C3FC73C1007C69895859608D8BAE16B2307FCB114ED2FD249FD24E4C82B33B195510EDE25145F8F2C466C6A87C9FF9105223FEBBDC568A6807FD2236C1DA9E"));
            var first = Hex("04DAD0B65394221CF9B051E1FECA5787D098DFE637FC90B9EF945D0C37725811805271A0461CDB8252D61F1C456FA3E59AB1F45B33ACCF5F58389E0577B8990BB3");
            var second = Hex("04D12DFB5289C8D4F81208B70270398C342296970A0BCCB74C736FC7554494BF6356FBF3CA366CC23E8157854C13C58D6AAC23F046ADA30F8353E74F33039872AB"
                + "22E8A59EC2FB3149C93949821296EDB8D6CCB8E4B85AEB30BB3C042F6EC44E6680E1106910B5FC2555A39484BAA7743D6B17C92BCF65B51F2839E2D3AFA8E04BDE0F06FBB460A5D9950350C0F1F92FB8F8"
                + "EB40DACDE7A4E2166203B784242411BC");
            using var client = new NoiseHandshake(null, KeyPair("C88F01F510D9AC3F70A292DAA2316DE544E9AAB8AFE84049C62A9C57862D1433"));
            using var server = new NoiseHandshake(key, KeyPair("C6EF9C5D78AE012A011164ACB397CE2088685D8F06BF9BE0B283AB46476BEE53"));

            Assert.That(client.WriteFirst(), Is.EqualTo(first));
            Assert.That(server.TryAnswer(first, out var answer), Is.True);
            Assert.That(answer, Is.EqualTo(second));
            Assert.That(client.TryFinish(second), Is.True);
            Assert.That(client.ServerKey, Is.EqualTo(key.PublicKey));

            foreach (var end in new[] { client, server })
            {
                Assert.That(end.Hash, Is.EqualTo(Hex("14886EB47F53054F1F03190E8EEDC4F5E0BA11025882CA1D8ACF2CF1DEC6832E")));
                Assert.That(Seal(end.ToServer, "to server"), Is.EqualTo(Hex("DBF478AB7BB747CA07140C27EB30E23AF8F315D64A86237D99")));
                Assert.That(Seal(end.ToClient, "to client"), Is.EqualTo(Hex("96D6475936DCB442C60815020898A98A774BC34BE38E46BF9D")));
                Assert.That(Seal(end.ToClient, "to client"), Is.EqualTo(Hex("542CB0B5D6A0E27678872FCBAFAF1E845BE5BE52C1571C8573")));
            }
        }

        [TestCase(0)]
        [TestCase(32)]
        public void Key_Derivation_Is_The_Usual_Hkdf(int inputBytes)
        {
            var chain = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            var input = new byte[inputBytes];
            var both = new byte[64];

            NoiseHandshake.Derive(chain, input, both.AsSpan(0, 32), both.AsSpan(32));

            Assert.That(both, Is.EqualTo(HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 64, chain)));
            if (inputBytes == 0)
            {
                Assert.That(both, Is.EqualTo(Hex("1d7e0d6f1d9da2d68dabed53b5f88345f3fd01cb75411fbe5aa4293bd8f430d63ed9b8035bbf370b8cfef7ff15007de45488e18660c84e3d996e8e6c658fa7f8")));
            }
        }

        // One shared secret in 256 starts with a zero byte, and there are two to a handshake.
        [Test]
        public void A_Thousand_Handshakes_Connect()
        {
            for (var i = 0; i < 1000; i++)
            {
                var peer = new NoiseClient(Prologue);
                var link = _loopback.Connect();
                var host = Accept();
                link.Send(peer.first);
                host.TryReceive(out _);
                link.TryReceive(out var second);
                peer.Finish(second);
                Assert.That(peer.hash, Is.EqualTo(host.ChannelBinding));
            }
        }

        // The point with x = 0 is a good one. The same with x = the field's prime is it again, written wrongly.
        [Test]
        public void X_Of_Zero_Is_Taken_And_The_Prime_In_Its_Place_Is_Not()
        {
            var prime = BigInteger.Parse("0FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF", NumberStyles.HexNumber);
            var b = BigInteger.Parse("05AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B", NumberStyles.HexNumber);
            var root = BigInteger.ModPow(b, (prime + 1) / 4, prime).ToByteArray(isUnsigned: true, isBigEndian: true);
            var key = new byte[PublicKeyBytes];
            key[0] = 4;
            root.CopyTo(key, PublicKeyBytes - root.Length);

            var link = _loopback.Connect();
            var host = (SecureTransport)Accept();
            link.Send(key);
            host.TryReceive(out _);
            Assert.That(host.IsSecured, Is.True, host.CryptoError);

            prime.ToByteArray(isUnsigned: true, isBigEndian: true).CopyTo(key, 1);
            AssertServerCloses(key);
        }

        // Noise's steps written a second time, from the specification and with nothing of the library's.
        [Test]
        public void Client_Written_From_The_Specification_Connects()
        {
            var peer = new NoiseClient(Prologue);
            var link = _loopback.Connect();
            var host = Accept();
            host.Send(Encoding.UTF8.GetBytes("challenge"));
            link.Send(peer.first);
            Assert.That(host.TryReceive(out _), Is.False);

            Assert.That(link.TryReceive(out var second), Is.True);
            Assert.That(second, Has.Length.EqualTo(SecondBytes));
            peer.Finish(second);

            Assert.That(peer.serverKey, Is.EqualTo(_key.PublicKey));
            Assert.That(peer.hash, Is.EqualTo(host.ChannelBinding));
            Assert.That(link.TryReceive(out var challenge), Is.True);
            Assert.That(NoiseClient.Open(peer.toClient, 0, null, challenge), Is.EqualTo(Encoding.UTF8.GetBytes("challenge")));

            // Past one byte of the counter, so its byte order shows.
            for (var i = 0; i < 300; i++)
            {
                link.Send(NoiseClient.Seal(peer.toServer, (ulong)i, BitConverter.GetBytes(i)));
                Assert.That(host.TryReceive(out var message), Is.True);
                Assert.That(message, Is.EqualTo(BitConverter.GetBytes(i)));
            }
        }

        [Test]
        public void Another_Prologue_Fails_The_Handshake()
        {
            var peer = new NoiseClient("Artmann.Net secure link 2");
            var link = _loopback.Connect();
            var host = Accept();
            link.Send(peer.first);
            host.TryReceive(out _);
            link.TryReceive(out var second);

            Assert.That(() => peer.Finish(second), Throws.InstanceOf<CryptographicException>());
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(FirstBytes - 1)]
        [TestCase(FirstBytes)]
        [TestCase(FirstBytes + 1)]
        [TestCase(SecondBytes)]
        [TestCase(1_000_000)]
        public void Bad_First_Message_Closes_The_Link(int bytes)
        {
            var frame = new byte[bytes];
            Array.Fill(frame, (byte)4);

            AssertServerCloses(frame);
        }

        [Test]
        public void Key_Off_The_Curve_Closes_The_Link()
        {
            var good = SecureKey.Create().PublicKey;
            AssertServerCloses(Changed(good, FirstBytes - 1, 1));

            // Compressed and hybrid points, and none of the forms.
            AssertServerCloses(Changed(good, 0, 4 ^ 2));
            AssertServerCloses(Changed(good, 0, 4 ^ 6));
            AssertServerCloses(Changed(good, 0, 4));

            var zero = new byte[FirstBytes];
            zero[0] = 4;
            AssertServerCloses(zero);

            var tooLarge = new byte[FirstBytes];
            Array.Fill(tooLarge, (byte)0xFF);
            tooLarge[0] = 4;
            AssertServerCloses(tooLarge);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(FirstBytes)]
        [TestCase(SecondBytes - 1)]
        [TestCase(SecondBytes)]
        [TestCase(SecondBytes + 1)]
        [TestCase(1_000_000)]
        public void Bad_Answer_Closes_The_Link(int bytes)
        {
            var frame = new byte[bytes];
            Array.Fill(frame, (byte)4);

            AssertClientCloses(_ => frame);
        }

        // In the server's one-time key, its sealed long-term key, that one's tag, and the payload's tag.
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(PublicKeyBytes)]
        [TestCase(2 * PublicKeyBytes)]
        [TestCase(SecondBytes - 1)]
        public void Changed_Answer_Closes_The_Link(int position)
        {
            AssertClientCloses(answer => Changed(answer, position, 1));
        }

        // Another client's answer is a real server's, but not to this client.
        [Test]
        public void Answer_To_Another_Client_Closes_The_Link()
        {
            var other = _loopback.Connect();
            var host = Accept();
            other.Send(SecureKey.Create().PublicKey);
            host.TryReceive(out _);
            other.TryReceive(out var answer);

            AssertClientCloses(_ => answer);
        }

        [Test]
        public void Sealed_Message_Cannot_Come_Before_The_Handshake()
        {
            AssertServerCloses(new byte[100]);
            AssertClientCloses(_ => new byte[100]);
        }

        [Test]
        public void Key_Loads_From_Its_Private_Key()
        {
            var loaded = SecureKey.Load(_key.PrivateKey);

            Assert.That(loaded.PublicKey, Is.EqualTo(_key.PublicKey));
            Assert.That(loaded.PrivateKey, Is.EqualTo(_key.PrivateKey));
            Assert.That(loaded.PublicKey, Has.Length.EqualTo(PublicKeyBytes));

            _listener = new SecureListener(_loopback, loaded);
            var client = SecureTransport.Client(_loopback.Connect(), _key.PublicKey);
            var host = Accept();
            host.TryReceive(out _);
            client.TryReceive(out _);
            Assert.That(client.IsSecured, Is.True);
        }

        [Test]
        public void Fingerprint_Is_The_Start_Of_The_Keys_Hash()
        {
            var hash = Convert.ToHexString(SHA256.HashData(_key.PublicKey)).ToLowerInvariant();

            Assert.That(_key.Fingerprint, Is.EqualTo(hash[..16]));
            Assert.That(SecureKey.FingerprintOf(_key.PublicKey), Is.EqualTo(_key.Fingerprint));
        }

        [Test]
        public void New_Keys_Differ()
        {
            Assert.That(SecureKey.Create().PublicKey, Is.Not.EqualTo(_key.PublicKey));
        }

        [Test]
        public void Bytes_That_Are_No_Key_Throw_A_Format_Exception()
        {
            var good = _key.PrivateKey;
            var all = new byte[good.Length];
            Array.Fill(all, (byte)0xFF);

            Assert.That(() => SecureKey.Load(null), Throws.TypeOf<FormatException>());
            Assert.That(() => SecureKey.Load(Array.Empty<byte>()), Throws.TypeOf<FormatException>());
            Assert.That(() => SecureKey.Load(good[..^1]), Throws.TypeOf<FormatException>());
            Assert.That(() => SecureKey.Load(new byte[good.Length]), Throws.TypeOf<FormatException>());
            Assert.That(() => SecureKey.Load(all), Throws.TypeOf<FormatException>());
            Assert.That(() => SecureKey.Load(Changed(good, 5, 1)), Throws.TypeOf<FormatException>());
            Assert.That(() => SecureKey.Load(Changed(good, good.Length - 1, 1)), Throws.TypeOf<FormatException>());
        }

        // The host's end of the link just connected, in a new poll.
        private ITransport Accept()
        {
            _listener.Poll();
            Assert.That(_listener.TryAccept(out var host), Is.True);
            return host;
        }

        private void AssertServerCloses(byte[] first)
        {
            var link = _loopback.Connect();
            var host = Accept();
            host.Send(new byte[] { 1 });
            link.Send(first);

            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(host.IsConnected, Is.False);
            Assert.That(link.IsConnected, Is.False);
            Assert.That(link.TryReceive(out _), Is.False, "It was answered.");
        }

        // change: the server's real answer, and what the client gets instead.
        private void AssertClientCloses(Func<byte[], byte[]> change)
        {
            LoopbackTransport.CreatePair(out var farEnd, out var clientEnd);
            var client = SecureTransport.Client(clientEnd, null);
            client.Send(new byte[] { 1 });
            Assert.That(farEnd.TryReceive(out var first), Is.True);

            var toServer = _loopback.Connect();
            var host = Accept();
            toServer.Send(first);
            host.TryReceive(out _);
            toServer.TryReceive(out var answer);
            farEnd.Send(change(answer));

            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsConnected, Is.False);
            Assert.That(client.IsSecured, Is.False);
            Assert.That(client.IsServerKeyWrong, Is.False);
            Assert.That(farEnd.IsConnected, Is.False);
            Assert.That(farEnd.TryReceive(out _), Is.False);
        }

        private static byte[] Hex(string digits)
        {
            return Convert.FromHexString(digits);
        }

        private static ECDiffieHellman KeyPair(string secret)
        {
            return ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = Hex(secret) });
        }

        private static byte[] Seal(NoiseCipher cipher, string text)
        {
            var bytes = new byte[text.Length + NoiseCipher.TagBytes];
            Assert.That(cipher.TryEncrypt(default, Encoding.ASCII.GetBytes(text), bytes), Is.True);
            return bytes;
        }

        private static byte[] Changed(byte[] bytes, int position, byte bits)
        {
            var changed = (byte[])bytes.Clone();
            changed[position] ^= bits;
            return changed;
        }

        private class NoiseClient
        {
            public readonly byte[] first;
            public byte[] serverKey;
            public byte[] hash;
            public byte[] toServer;
            public byte[] toClient;

            private readonly ECDiffieHellman _e = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            private byte[] _chain;

            public NoiseClient(string prologue)
            {
                hash = Encoding.ASCII.GetBytes("Noise_NX_P256_AESGCM_SHA256".PadRight(32, '\0'));
                _chain = hash;
                MixHash(Encoding.ASCII.GetBytes(prologue));
                var q = _e.ExportParameters(false).Q;
                first = new byte[] { 4 }.Concat(q.X).Concat(q.Y).ToArray();
                MixHash(first);
                MixHash(Array.Empty<byte>());
            }

            public void Finish(byte[] second)
            {
                var re = second[..65];
                var sealedKey = second[65..146];
                var payload = second[146..];

                MixHash(re);
                var k = MixKey(re);
                serverKey = Open(k, 0, hash, sealedKey);
                MixHash(sealedKey);
                k = MixKey(serverKey);
                Assert.That(Open(k, 0, hash, payload), Is.Empty);
                MixHash(payload);
                (toServer, toClient) = Hkdf(Array.Empty<byte>());
            }

            public static byte[] Open(byte[] key, ulong n, byte[] ad, byte[] cipher)
            {
                using var aes = new AesGcm(key, 16);
                var plain = new byte[cipher.Length - 16];
                aes.Decrypt(Nonce(n), cipher[..^16], cipher[^16..], plain, ad);
                return plain;
            }

            public static byte[] Seal(byte[] key, ulong n, byte[] plain)
            {
                using var aes = new AesGcm(key, 16);
                var cipher = new byte[plain.Length];
                var tag = new byte[16];
                aes.Encrypt(Nonce(n), plain, cipher, tag);
                return cipher.Concat(tag).ToArray();
            }

            private static byte[] Nonce(ulong n)
            {
                return new byte[4].Concat(BitConverter.GetBytes(n).Reverse()).ToArray();
            }

            private void MixHash(byte[] data)
            {
                hash = SHA256.HashData(hash.Concat(data).ToArray());
            }

            private byte[] MixKey(byte[] publicKey)
            {
                using var other = ECDiffieHellman.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..] },
                });
                (_chain, var k) = Hkdf(_e.DeriveRawSecretAgreement(other.PublicKey));
                return k;
            }

            private (byte[] first, byte[] second) Hkdf(byte[] input)
            {
                var temp = HMACSHA256.HashData(_chain, input);
                var one = HMACSHA256.HashData(temp, new byte[] { 1 });
                return (one, HMACSHA256.HashData(temp, one.Append((byte)2).ToArray()));
            }
        }
    }
}
