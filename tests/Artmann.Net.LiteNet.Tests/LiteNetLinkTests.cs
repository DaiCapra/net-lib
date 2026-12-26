using Artmann.Net.Tests;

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
