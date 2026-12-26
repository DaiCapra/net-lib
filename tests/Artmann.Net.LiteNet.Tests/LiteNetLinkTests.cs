using System.Net;
using Artmann.Net.Tests;
using LiteNetLib;

namespace Artmann.Net.LiteNet.Tests
{
    // One UDP link on localhost, without a session on it.
    public class LiteNetLinkTests
    {
        private const string Key = "test";
        private const int MaxPolls = 500;

        private LiteNetListener _listener;
        private LiteNetConnector _client;

        [SetUp]
        public void Start()
        {
            _listener = new LiteNetListener(Key);
            Assert.That(_listener.Start(0, localOnly: true), Is.True, "could not open a UDP port");
            _client = new LiteNetConnector(Key);
        }

        [TearDown]
        public void Stop()
        {
            _client.Close();
            _listener.Stop();
        }

        [Test]
        public void Client_Close_Reason_Reaches_The_Host()
        {
            var hostEnd = Connect();

            _client.Close(NetDisconnectReason.OutOfSync);
            PollUntil(() => !hostEnd.IsConnected);

            Assert.That(hostEnd.IsConnected, Is.False);
            Assert.That(hostEnd.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.OutOfSync));
        }

        [Test]
        public void Client_Close_Without_A_Reason_Is_Unknown_To_The_Host()
        {
            var hostEnd = Connect();

            _client.Close();
            PollUntil(() => !hostEnd.IsConnected);

            Assert.That(hostEnd.IsConnected, Is.False);
            Assert.That(hostEnd.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Unknown));
        }

        [Test]
        public void Host_Close_Reason_Reaches_The_Client()
        {
            var hostEnd = Connect();

            hostEnd.Close(NetDisconnectReason.Kicked);
            PollUntil(() => !_client.IsConnected);

            Assert.That(_client.IsConnected, Is.False);
            Assert.That(_client.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Kicked));
        }

        [Test]
        public void Undefined_Reason_From_The_Host_Is_Unknown()
        {
            var hostEnd = Connect();

            hostEnd.Close((NetDisconnectReason)200);
            PollUntil(() => !_client.IsConnected);

            Assert.That(_client.IsConnected, Is.False);
            Assert.That(_client.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Unknown));
        }

        [Test]
        public void Undefined_Reason_From_The_Client_Is_Unknown()
        {
            var hostEnd = Connect();

            _client.Close((NetDisconnectReason)200);
            PollUntil(() => !hostEnd.IsConnected);

            Assert.That(hostEnd.IsConnected, Is.False);
            Assert.That(hostEnd.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.Unknown));
        }

        [Test]
        public void Failed_Socket_Start_Ends_The_Session_As_Disconnected()
        {
            var connector = new NoSocketConnector();
            var session = new ClientSession(new CounterGame());

            var isStarted = connector.Connect("127.0.0.1", _listener.Port);
            session.Connect(connector, new HelloMessage { protocol = NetProtocol.Version, name = "Client" }, "");
            session.Update(0f);

            Assert.That(isStarted, Is.False);
            Assert.That(connector.IsConnected, Is.False);
            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        [Test]
        public void Links_Of_A_Stopped_Listener_Are_Closed()
        {
            var hostEnd = Connect();

            _listener.Stop();

            Assert.That(hostEnd.IsConnected, Is.False);
        }

        [Test]
        public void Client_Threads_End_Once_The_Host_Has_Heard_The_Close()
        {
            Connect();

            _client.Close();
            PollUntil(() => !_client.IsRunning);

            Assert.That(_client.IsRunning, Is.False);
        }

        // Nothing answers at the first address, as with an IPv6 one that can't be reached.
        [Test]
        public void Next_Address_Is_Tried_When_The_First_Does_Not_Answer()
        {
            var connector = new TwoAddressConnector();
            ITransport hostEnd = null;
            try
            {
                Assert.That(connector.Connect("host", _listener.Port), Is.True);
                var until = Environment.TickCount64 + 15000;
                while (hostEnd == null && Environment.TickCount64 < until)
                {
                    connector.TryReceive(out _);
                    _listener.Poll();
                    _listener.TryAccept(out hostEnd);
                    Thread.Sleep(5);
                }

                Assert.That(hostEnd, Is.Not.Null, "the second address was not tried");
                Assert.That(connector.IsConnected, Is.True);
            }
            finally
            {
                connector.Close();
            }
        }

        [Test]
        public void Port_That_Can_Not_Be_One_Closes_The_Link()
        {
            Assert.That(_client.Connect("127.0.0.1", 70000), Is.False);
            Assert.That(_client.IsConnected, Is.False);
        }

        // The far end says how many packets a frame has, and memory is taken for them all.
        [Test]
        public void Frame_In_More_Packets_Than_Ours_Is_Dropped()
        {
            var raw = StartRaw(new EventBasedNetListener());
            try
            {
                var peer = raw.Connect("127.0.0.1", _listener.Port, Key);
                ITransport hostEnd = null;
                PollUntil(() => _listener.TryAccept(out hostEnd));
                PollUntil(() => peer.ConnectionState == ConnectionState.Connected);

                // A whole message to the splitter, in four times as many packets as a frame needs.
                peer.Send(new byte[4 * ChannelStripes.FrameBytes], 0, DeliveryMethod.ReliableOrdered);
                byte[] message = null;
                for (var i = 0; i < 50 && message == null; i++)
                {
                    _listener.Poll();
                    hostEnd.TryReceive(out message);
                    Thread.Sleep(5);
                }

                Assert.That(message, Is.Null);
            }
            finally
            {
                raw.Stop();
            }
        }

        [Test]
        public void Nothing_Behind_A_Bad_Frame_Is_Read()
        {
            NetPeer peer = null;
            var events = new EventBasedNetListener();
            events.ConnectionRequestEvent += request => request.Accept();
            events.PeerConnectedEvent += connected => peer = connected;
            var raw = StartRaw(events);
            try
            {
                _client.Connect("127.0.0.1", raw.LocalPort);
                PollUntil(() =>
                {
                    raw.PollEvents();
                    return peer != null;
                });

                peer.Send(new byte[] { 9, 1 }, 0, DeliveryMethod.ReliableOrdered);
                peer.Send(new byte[] { 0, 1 }, 0, DeliveryMethod.ReliableOrdered);
                raw.TriggerUpdate();
                Thread.Sleep(200);

                Assert.That(_client.TryReceive(out _), Is.False);
                Assert.That(_client.IsConnected, Is.False);
            }
            finally
            {
                raw.Stop();
            }
        }

        // LiteNetLib without our link on it: an end that sends what ours never would.
        private static NetManager StartRaw(EventBasedNetListener events)
        {
            var raw = new NetManager(events) { ChannelsCount = ChannelStripes.Channels };
            Assert.That(raw.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0), Is.True, "could not open a UDP port");
            return raw;
        }

        private ITransport Connect()
        {
            _client.Connect("127.0.0.1", _listener.Port);
            ITransport hostEnd = null;
            PollUntil(() => _listener.TryAccept(out hostEnd));
            Assert.That(hostEnd, Is.Not.Null, "the client did not connect");
            return hostEnd;
        }

        private void PollUntil(Func<bool> done)
        {
            for (var i = 0; i < MaxPolls && !done(); i++)
            {
                _listener.Poll();
                _client.TryReceive(out _);
                Thread.Sleep(2);
            }
        }

        private sealed class TwoAddressConnector : LiteNetConnector
        {
            public TwoAddressConnector()
                : base(Key)
            {
            }

            protected override bool Open(int port, bool localOnly)
            {
                return base.Open(port, localOnly: true);
            }

            protected override IEnumerable<IPAddress> Resolve(string host)
            {
                return new[] { IPAddress.Parse("127.0.0.2"), IPAddress.Loopback };
            }
        }

        // The system gives it no socket.
        private sealed class NoSocketConnector : LiteNetConnector
        {
            public NoSocketConnector()
                : base(Key)
            {
            }

            protected override bool Open(int port, bool localOnly)
            {
                return false;
            }
        }
    }
}
