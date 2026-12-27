using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Artmann.Net.Tests
{
    public class SecureTransportTests
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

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

        [Test]
        public void Messages_Go_Both_Ways()
        {
            var (host, client) = Connect();

            client.Send(Bytes("to host"));
            host.Send(Bytes("to client"));
            host.Send(Array.Empty<byte>());

            Assert.That(Read(host), Is.EqualTo("to host"));
            Assert.That(Read(client), Is.EqualTo("to client"));
            Assert.That(Read(client), Is.Empty);
            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsConnected && host.IsConnected, Is.True);
        }

        [Test]
        public void Message_Of_Megabytes_Comes_Out_Whole()
        {
            var (host, client) = Connect();
            var large = new byte[5_000_000];
            new Random(1).NextBytes(large);

            host.Send(large);

            Assert.That(client.TryReceive(out var message), Is.True);
            Assert.That(message.AsSpan().SequenceEqual(large), Is.True);
        }

        [Test]
        public void Sends_Before_The_Handshake_Arrive_In_Order()
        {
            var client = SecureTransport.Client(_loopback.Connect(), null);
            var host = Accept();
            client.Send(Bytes("a"));
            client.Send(Bytes("b"));
            host.Send(Bytes("1"));
            host.Send(Bytes("2"));

            Assert.That(client.IsSecured, Is.False);
            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(Read(client), Is.EqualTo("1"));
            client.Send(Bytes("c"));

            Assert.That(Read(client), Is.EqualTo("2"));
            Assert.That(Read(host) + Read(host) + Read(host), Is.EqualTo("abc"));
        }

        [TestCase(1, 64 * 1024)]
        [TestCase(5000, 0)]
        public void Too_Much_Waiting_For_The_Handshake_Closes_The_Link(int count, int bytes)
        {
            var inner = _loopback.Connect();
            var client = SecureTransport.Client(inner, null);

            for (var i = 0; i < count; i++)
            {
                client.Send(new byte[bytes]);
            }

            Assert.That(client.IsConnected, Is.False);
            Assert.That(inner.IsConnected, Is.False);
        }

        [Test]
        public void Inner_Link_Carries_No_Plain_Text()
        {
            var tap = new TapLink(_loopback.Connect());
            var client = SecureTransport.Client(tap, null);
            client.Send(Bytes("secret before"));
            var host = Accept();
            host.TryReceive(out _);
            client.TryReceive(out _);
            client.Send(Bytes("secret after"));
            client.Send(Bytes("secret after"));

            // The handshake's, then the three.
            Assert.That(tap.sent, Has.Count.EqualTo(4));
            Assert.That(tap.sent.Select(Encoding.Latin1.GetString), Has.None.Contain("secret"));
            Assert.That(tap.sent[3], Is.Not.EqualTo(tap.sent[2]));
            Assert.That(tap.sent[3], Has.Length.EqualTo("secret after".Length + SecureTransport.Overhead));
        }

        [Test]
        public void Channel_Binding_Is_The_Same_At_Both_Ends_And_Another_On_Each_Connection()
        {
            var (host, client) = Connect();
            var (_, second) = Connect();

            Assert.That(client.ChannelBinding, Has.Length.EqualTo(32));
            Assert.That(host.ChannelBinding, Is.EqualTo(client.ChannelBinding));
            Assert.That(second.ChannelBinding, Is.Not.EqualTo(client.ChannelBinding));
        }

        [Test]
        public void Channel_Binding_And_Key_Are_Null_Before_The_Handshake_And_On_A_Plain_Link()
        {
            ITransport plain = _loopback.Connect();
            var client = SecureTransport.Client(plain, null);

            Assert.That(plain.ChannelBinding, Is.Null);
            Assert.That(client.ChannelBinding, Is.Null);
            Assert.That(client.ServerKey, Is.Null);
        }

        [Test]
        public void Both_Ends_Know_The_Servers_Key()
        {
            var (host, client) = Connect();

            Assert.That(client.ServerKey, Is.EqualTo(_key.PublicKey));
            Assert.That(((SecureTransport)host).ServerKey, Is.EqualTo(_key.PublicKey));
        }

        [Test]
        public void Expected_Key_Connects()
        {
            var (host, client) = Connect(_key.PublicKey);

            client.Send(Bytes("hi"));

            Assert.That(client.IsSecured, Is.True);
            Assert.That(client.IsServerKeyWrong, Is.False);
            Assert.That(Read(host), Is.EqualTo("hi"));
        }

        [Test]
        public void Another_Key_Than_Expected_Closes_The_Link_With_Nothing_Sent()
        {
            var tap = new TapLink(_loopback.Connect());
            var client = SecureTransport.Client(tap, SecureKey.Create().PublicKey);
            client.Send(Bytes("for the real server"));
            var host = Accept();
            host.TryReceive(out _);

            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsServerKeyWrong, Is.True);
            Assert.That(client.IsSecured, Is.False);
            Assert.That(client.IsConnected, Is.False);
            Assert.That(host.IsConnected, Is.False);
            Assert.That(tap.sent, Has.Count.EqualTo(1));
        }

        // The first byte, the last one of the text, the tag.
        [TestCase(0)]
        [TestCase(6)]
        [TestCase(7)]
        [TestCase(22)]
        public void Changed_Message_Closes_The_Link(int position)
        {
            AssertCloses(0, (sent, message) =>
            {
                message[position] ^= 1;
                return new[] { message };
            });
        }

        [Test]
        public void Shortened_Message_Closes_The_Link()
        {
            AssertCloses(0, (sent, message) => new[] { message[..^1] });
            AssertCloses(0, (sent, message) => new[] { message[..(SecureTransport.Overhead - 1)] });
            AssertCloses(0, (sent, message) => new[] { Array.Empty<byte>() });
        }

        [Test]
        public void Left_Out_Message_Closes_The_Link()
        {
            AssertCloses(1, (sent, message) => sent == 1 ? Array.Empty<byte[]>() : new[] { message });
        }

        [Test]
        public void Message_Sent_Again_Closes_The_Link()
        {
            var (host, client, tap) = ConnectTapped();
            client.Send(Bytes("once"));
            tap.SendAsIs(tap.sent[^1]);

            Assert.That(Read(host), Is.EqualTo("once"));
            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(client.IsConnected, Is.False);
        }

        [Test]
        public void Handshake_Message_After_The_Handshake_Closes_The_Link()
        {
            var (host, _, tap) = ConnectTapped();
            tap.SendAsIs(tap.sent[0]);

            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(host.IsConnected, Is.False);

            LoopbackTransport.CreatePair(out var farEnd, out var clientEnd);
            var client = SecureTransport.Client(clientEnd, null);
            farEnd.TryReceive(out var first);
            var toServer = _loopback.Connect();
            toServer.Send(first);
            Accept().TryReceive(out _);
            toServer.TryReceive(out var answer);
            farEnd.Send(answer);
            farEnd.Send(answer);

            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsSecured, Is.True);
            Assert.That(client.IsConnected, Is.False);
        }

        [Test]
        public void Two_Clients_Facing_Each_Other_Close()
        {
            LoopbackTransport.CreatePair(out var one, out var other);
            var first = SecureTransport.Client(one, null);
            var second = SecureTransport.Client(other, null);

            Assert.That(first.TryReceive(out _), Is.False);
            Assert.That(second.TryReceive(out _), Is.False);
            Assert.That(first.IsConnected || second.IsConnected, Is.False);
            Assert.That(first.IsSecured || second.IsSecured, Is.False);
        }

        [Test]
        public void Client_That_Closes_Before_The_Answer_Gets_None()
        {
            var inner = _loopback.Connect();
            var client = SecureTransport.Client(inner, null);
            var host = Accept();
            client.Close();

            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(host.IsConnected, Is.False);
            Assert.That(inner.TryReceive(out _), Is.False);
        }

        [Test]
        public void Client_Closed_Before_The_Answer_Ends_Closed()
        {
            var client = SecureTransport.Client(_loopback.Connect(), null);
            Accept().Close(NetDisconnectReason.HostClosed);

            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsConnected || client.IsSecured, Is.False);
            Assert.That(client.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.HostClosed));
        }

        [Test]
        public void Answer_And_What_Followed_It_Are_Read_After_The_Close()
        {
            var client = SecureTransport.Client(_loopback.Connect(), null);
            var host = Accept();
            host.Send(Bytes("why"));
            host.TryReceive(out _);
            host.Close();

            Assert.That(Read(client), Is.EqualTo("why"));
            Assert.That(client.IsSecured, Is.True);
        }

        [Test]
        public void Handshakes_Over_The_Budget_Wait_For_Later_Polls()
        {
            const int Count = 2 * SecureListener.AnswersPerPoll + 1;
            var clients = new List<SecureTransport>();
            for (var i = 0; i < Count; i++)
            {
                clients.Add(SecureTransport.Client(_loopback.Connect(), null));
                clients[i].Send(Bytes($"first {i}"));
            }

            _listener.Poll();
            var hosts = new List<ITransport>();
            while (_listener.TryAccept(out var host))
            {
                host.Send(Bytes($"challenge {hosts.Count}"));
                hosts.Add(host);
            }

            for (var done = SecureListener.AnswersPerPoll; done < Count + SecureListener.AnswersPerPoll; done += SecureListener.AnswersPerPoll)
            {
                // Asking again in the same poll changes nothing.
                hosts.ForEach(host => Assert.That(host.TryReceive(out _), Is.False));
                hosts.ForEach(host => Assert.That(host.TryReceive(out _), Is.False));
                var secured = hosts.Select(host => host.ChannelBinding != null);
                Assert.That(secured, Is.EqualTo(Enumerable.Range(0, Count).Select(i => i < done)));
                Assert.That(hosts.All(host => host.IsConnected), Is.True);
                _listener.Poll();
            }

            for (var i = 0; i < Count; i++)
            {
                Assert.That(Read(clients[i]), Is.EqualTo($"challenge {i}"));
                clients[i].Send(Bytes("second"));
                Assert.That(Read(hosts[i]), Is.EqualTo($"first {i}"));
                Assert.That(Read(hosts[i]), Is.EqualTo("second"));
            }
        }

        [Test]
        public void Answer_And_What_Waited_Go_Out_At_Once()
        {
            var tap = new TapLink(_loopback.Connect());
            var client = SecureTransport.Client(tap, null);
            var counting = new FlushCounter(_loopback);
            _listener = new SecureListener(counting, _key);
            Accept().TryReceive(out _);
            Assert.That(counting.flushes, Is.EqualTo(1));

            client.Send(Bytes("waits"));
            client.TryReceive(out _);
            Assert.That(tap.sentAtFlush, Is.EqualTo(2));
        }

        // A bad peer is no failure of ours.
        [Test]
        public void Own_Crypto_Failure_Is_Told_Apart_From_A_Bad_Peer()
        {
            var bad = _loopback.Connect();
            bad.Send(new byte[5]);
            var refused = (SecureTransport)Accept();
            refused.TryReceive(out _);
            Assert.That(refused.IsConnected, Is.False);
            Assert.That(refused.CryptoError, Is.Null);

            // A key of another curve stands for a platform that can't do this one.
            var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
            SecureTransport.Client(_loopback.Connect(), null);
            var broken = (SecureTransport)Accept();
            typeof(SecureTransport).GetField("_handshake", Private).SetValue(broken, new NoiseHandshake(_key, other));

            Assert.That(broken.TryReceive(out _), Is.False);
            Assert.That(broken.IsConnected, Is.False);
            Assert.That(broken.CryptoError, Does.Contain("Exception"));
        }

        // Each direction has its own key.
        [Test]
        public void Message_Sent_Back_To_Its_Sender_Closes_The_Link()
        {
            var tap = new TapLink(_loopback.Connect());
            var client = SecureTransport.Client(tap, null);
            var host = Accept();
            host.TryReceive(out _);
            client.TryReceive(out _);
            client.Send(Bytes("mine"));
            tap.inbox.Enqueue(tap.sent[^1]);

            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsConnected, Is.False);
        }

        [Test]
        public void Used_Up_Counter_Closes_The_Link()
        {
            var (host, client) = Connect();
            SetCounter(client, "_sending", ulong.MaxValue - 1);
            SetCounter(host, "_receiving", ulong.MaxValue - 1);

            client.Send(Bytes("last"));
            Assert.That(client.IsConnected, Is.True);
            client.Send(Bytes("one more"));

            Assert.That(client.IsConnected, Is.False);
            Assert.That(Read(host), Is.EqualTo("last"));
            Assert.That(host.TryReceive(out _), Is.False);
        }

        [Test]
        public void Close_Reason_Reaches_The_Other_End()
        {
            var (host, client) = Connect();

            host.Close(NetDisconnectReason.Kicked);

            Assert.That(client.IsConnected, Is.False);
            Assert.That(client.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Kicked));
            Assert.That(host.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Unknown));
        }

        // A host says why it refuses a player, and closes.
        [Test]
        public void What_Came_Before_The_Close_Is_Still_Read()
        {
            var (host, client) = Connect();
            host.Send(Bytes("a"));
            host.Send(Bytes("b"));
            host.Close();

            Assert.That(Read(client) + Read(client), Is.EqualTo("ab"));
            Assert.That(client.TryReceive(out _), Is.False);
        }

        [Test]
        public void Closed_Link_Takes_Every_Call()
        {
            var (host, client) = Connect();
            client.Close();
            client.Close();
            client.Send(Bytes("late"));
            client.Flush();
            host.Send(Bytes("late"));

            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(client.ServerKey, Is.Not.Null);
        }

        [Test]
        public void Listener_Stop_Closes_The_Links_Not_Taken_Yet()
        {
            var client = SecureTransport.Client(_loopback.Connect(), null);

            _listener.Stop();

            Assert.That(client.IsConnected, Is.False);
            Assert.That(_listener.TryAccept(out var link), Is.False);
            Assert.That(link, Is.Null);
        }

        // change: how many messages went through before, and the sealed message; gives what the far end gets instead.
        // reads: how many messages the far end gets out of it.
        private void AssertCloses(int reads, Func<int, byte[], byte[][]> change)
        {
            var (host, client, tap) = ConnectTapped();
            var count = 0;
            tap.change = message => change(count++, message);
            client.Send(Bytes("message"));
            client.Send(Bytes("message"));
            client.Send(Bytes("message"));

            var read = 0;
            Assert.DoesNotThrow(() =>
            {
                while (host.TryReceive(out var message))
                {
                    Assert.That(message, Is.EqualTo(Bytes("message")));
                    read++;
                }
            });

            Assert.That(read, Is.EqualTo(reads));
            Assert.That(host.IsConnected, Is.False);
            Assert.That(client.IsConnected, Is.False);
        }

        private (ITransport host, SecureTransport client) Connect(byte[] expectedServerKey = null)
        {
            var (host, client, _) = ConnectTapped(expectedServerKey);
            return (host, client);
        }

        private (ITransport host, SecureTransport client, TapLink tap) ConnectTapped(byte[] expectedServerKey = null)
        {
            var tap = new TapLink(_loopback.Connect());
            var client = SecureTransport.Client(tap, expectedServerKey);
            var host = Accept();
            Assert.That(host.TryReceive(out _), Is.False);
            Assert.That(client.TryReceive(out _), Is.False);
            Assert.That(client.IsSecured, Is.True);
            return (host, client, tap);
        }

        // The host's end of the link just connected, in a new poll.
        private ITransport Accept()
        {
            _listener.Poll();
            Assert.That(_listener.TryAccept(out var host), Is.True);
            return host;
        }

        private static void SetCounter(ITransport link, string cipher, ulong value)
        {
            var state = typeof(SecureTransport).GetField(cipher, Private).GetValue(link);
            state.GetType().GetField("_counter", Private).SetValue(state, value);
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static string Read(ITransport link)
        {
            Assert.That(link.TryReceive(out var message), Is.True);
            return Encoding.UTF8.GetString(message);
        }

        private class FlushCounter : INetListener
        {
            public int flushes;

            private readonly INetListener _inner;

            public FlushCounter(INetListener inner)
            {
                _inner = inner;
            }

            public bool TryAccept(out ITransport link) => _inner.TryAccept(out link);

            public void Poll() => _inner.Poll();

            public void Flush() => flushes++;

            public void Stop() => _inner.Stop();
        }

        // Someone on the wire: sees what one end sends, and can change it or put in more.
        private class TapLink : ITransport
        {
            public readonly List<byte[]> sent = new();
            public readonly Queue<byte[]> inbox = new();
            public int sentAtFlush;
            public Func<byte[], byte[][]> change = message => new[] { message };

            private readonly ITransport _inner;

            public TapLink(ITransport inner)
            {
                _inner = inner;
            }

            public bool IsConnected => _inner.IsConnected;
            public string Address => _inner.Address;
            public NetDisconnectReason RemoteCloseReason => _inner.RemoteCloseReason;

            public void Send(byte[] message)
            {
                sent.Add(message);
                foreach (var changed in change(message))
                {
                    _inner.Send(changed);
                }
            }

            public void Flush()
            {
                sentAtFlush = sent.Count;
            }

            public void SendAsIs(byte[] message)
            {
                _inner.Send(message);
            }

            public bool TryReceive(out byte[] message)
            {
                return inbox.TryDequeue(out message) || _inner.TryReceive(out message);
            }

            public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
            {
                _inner.Close(reason);
            }
        }
    }
}
