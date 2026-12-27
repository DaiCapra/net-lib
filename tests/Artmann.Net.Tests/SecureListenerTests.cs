using System.Reflection;
using System.Security.Cryptography;

namespace Artmann.Net.Tests
{
    // What the server's owner reads in the log when links fail.
    public class SecureListenerTests : ILogger
    {
        private const string Address = "10.0.0.7";

        private readonly SecureKey _key = SecureKey.Create();
        private readonly List<string> _lines = new();
        private AddressListener _links;
        private SecureListener _listener;

        [SetUp]
        public void Listen()
        {
            _lines.Clear();
            _links = new AddressListener { address = Address };
            _listener = new SecureListener(_links, _key, this);
        }

        [Test]
        public void Bad_Handshake_Is_Logged_Once_With_The_Address()
        {
            var bad = _links.Connect();
            bad.Send(new byte[5]);
            var link = Accept();

            link.TryReceive(out _);
            link.TryReceive(out _);
            link.Close();

            Assert.That(_lines.Single(), Does.StartWith("Warn").And.Contains(Address).And.Contains("handshake"));
        }

        [Test]
        public void Message_That_Is_Not_The_Clients_Is_Logged()
        {
            var inner = _links.Connect();
            SecureTransport.Client(inner, null);
            var link = Accept();
            link.TryReceive(out _);
            Assert.That(link.ChannelBinding, Is.Not.Null);

            inner.Send(new byte[SecureTransport.Overhead + 1]);
            link.TryReceive(out _);

            Assert.That(link.IsConnected, Is.False);
            Assert.That(_lines.Single(), Does.StartWith("Warn").And.Contains(Address));
        }

        [Test]
        public void Link_That_Plays_And_Leaves_Is_Not_Logged()
        {
            var client = SecureTransport.Client(_links.Connect(), null);
            var link = Accept();
            link.TryReceive(out _);
            client.TryReceive(out _);
            client.Send(new byte[] { 1 });
            Assert.That(link.TryReceive(out _), Is.True);

            client.Close();
            link.TryReceive(out _);

            Assert.That(_lines, Is.Empty);
        }

        [Test]
        public void Machine_That_Cannot_Encrypt_Is_Logged_Once_For_All_Links()
        {
            for (var i = 0; i < 3; i++)
            {
                SecureTransport.Client(_links.Connect(), null);
                var link = Accept();
                BreakCrypto(link);
                link.TryReceive(out _);
                Assert.That(link.IsConnected, Is.False);
            }

            Assert.That(_lines.Single(), Does.StartWith("Error").And.Contains("Exception"));
        }

        [Test]
        public void Logged_Address_Has_No_Control_Characters_And_Is_Cut()
        {
            _links.address = "a\r\n\u001b[31m\u202e" + new string('b', 5000);
            _links.Connect().Send(new byte[5]);

            Accept().TryReceive(out _);

            Assert.That(_lines.Single(), Does.Contain("a[31mbbb").And.Length.LessThan(400));
        }

        [Test]
        public void Listener_Without_A_Logger_Closes_Bad_Links_All_The_Same()
        {
            _listener = new SecureListener(_links, _key);
            _links.Connect().Send(new byte[5]);
            var link = Accept();

            Assert.That(link.TryReceive(out _), Is.False);

            Assert.That(link.IsConnected, Is.False);
        }

        public void Log(LogLevel level, string message)
        {
            _lines.Add($"{level} {message}");
        }

        private ITransport Accept()
        {
            _listener.Poll();
            Assert.That(_listener.TryAccept(out var link), Is.True);
            return link;
        }

        // A key of another curve stands for a platform that can't do this one.
        private void BreakCrypto(ITransport link)
        {
            var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
            typeof(SecureTransport).GetField("_handshake", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(link, new NoiseHandshake(_key, other));
        }
    }
}
