using System.Net;
using System.Net.Sockets;
using Artmann.Net.Tests;

namespace Artmann.Net.LiteNet.Tests
{
    // What a stopping host does until its players have heard. They reach it through a relay that can lose packets.
    public class LiteNetStopTests
    {
        private const string Key = "test";
        private const int WaitMs = 5000;

        private LiteNetListener _listener;
        private LossyRelay _relay;
        private LiteNetConnector _client;

        [SetUp]
        public void Start()
        {
            _listener = new LiteNetListener(Key);
            Assert.That(_listener.Start(0, localOnly: true), Is.True, "could not open a UDP port");
            _relay = new LossyRelay(_listener.Port);
            _client = new LiteNetConnector(Key);
        }

        [TearDown]
        public void Stop()
        {
            _client.Close();
            _listener.Stop();
            _listener.WaitUntilStopped(WaitMs);
            _relay.Dispose();
        }

        [Test]
        public void Stopping_Host_Is_Heard_When_The_First_Packet_Is_Lost()
        {
            var host = new HostSession(new CounterGame());
            host.Listen(_listener, new NetHostSettings { hostName = "Host", maxPlayers = 8 });
            var session = new ClientSession(new CounterGame());
            var reason = NetDisconnectReason.Unknown;
            session.Disconnected += (_, why, _) => reason = why;
            _client.Connect("127.0.0.1", _relay.Port);
            session.Connect(_client, "Client");
            Until(() =>
            {
                host.Update(0f);
                session.Update(0f);
                return session.State == NetClientState.Ready;
            });
            Assert.That(session.LoadWorld(), Is.True);

            _relay.disconnectsToLose = 1;
            host.Stop();
            Until(() =>
            {
                session.Update(0f);
                return session.State == NetClientState.Disconnected;
            });

            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(reason, Is.EqualTo(NetDisconnectReason.HostClosed));
            Assert.That(_listener.WaitUntilStopped(WaitMs), Is.True);
        }

        // One that was accepted by LiteNetLib and not yet taken by the game is told too.
        [Test]
        public void Client_Without_A_Session_Is_Told()
        {
            Connect();

            _listener.Stop();
            Until(() =>
            {
                _client.TryReceive(out _);
                return !_client.IsConnected;
            });

            Assert.That(_client.IsConnected, Is.False);
        }

        [Test]
        public void Stop_Returns_While_A_Silent_Player_Is_Told_And_The_Port_Is_Free_After()
        {
            var link = Connect();
            var port = _listener.Port;
            _relay.disconnectsToLose = int.MaxValue;

            _listener.Stop();
            _listener.Stop();

            Assert.That(link.IsConnected, Is.False);
            Assert.That(_listener.TryAccept(out _), Is.False);
            Assert.That(_listener.WaitUntilStopped(0), Is.False);
            Assert.That(_listener.WaitUntilStopped(WaitMs), Is.True);
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
            Assert.DoesNotThrow(() => socket.Bind(new IPEndPoint(IPAddress.Loopback, port)));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Host_Again_On_The_Same_Port(bool withSameListener)
        {
            Connect();
            var port = _listener.Port;
            _relay.disconnectsToLose = int.MaxValue;
            _listener.Stop();
            Assert.That(_listener.WaitUntilStopped(0), Is.False);

            if (!withSameListener)
            {
                _listener = new LiteNetListener(Key);
            }

            Assert.That(_listener.Start(port, localOnly: true), Is.True);
            Assert.That(_listener.Port, Is.EqualTo(port));

            // The new session takes players.
            _client.Close();
            _client = new LiteNetConnector(Key);
            _client.Connect("127.0.0.1", port);
            Assert.That(Accept(), Is.Not.Null);
        }

        // It is not let in by the stopping one, and goes on asking until the next one is there.
        [Test]
        public void Client_That_Asks_While_The_Host_Stops_Reaches_The_Next_One()
        {
            Connect();
            var port = _listener.Port;
            _relay.disconnectsToLose = int.MaxValue;
            _listener.Stop();
            var late = new LiteNetConnector(Key);
            try
            {
                late.Connect("127.0.0.1", port);
                Thread.Sleep(100);
                _listener.Poll();
                Assert.That(_listener.TryAccept(out _), Is.False);
                Assert.That(_listener.WaitUntilStopped(0), Is.False);

                Assert.That(_listener.Start(port, localOnly: true), Is.True);
                Assert.That(Accept(), Is.Not.Null);
                Assert.That(late.IsConnected, Is.True);
            }
            finally
            {
                late.Close();
            }
        }

        [Test]
        public void Nobody_To_Tell_Closes_The_Socket_At_Once()
        {
            _listener.Stop();

            Assert.That(_listener.WaitUntilStopped(0), Is.True);
        }

        [Test]
        public void Listener_That_Runs_Is_Not_Stopped()
        {
            Assert.That(_listener.WaitUntilStopped(0), Is.False);
        }

        [Test]
        public void Listener_That_Never_Started_Can_Stop()
        {
            var listener = new LiteNetListener(Key);

            Assert.DoesNotThrow(listener.Stop);
            Assert.DoesNotThrow(listener.Stop);
            Assert.That(listener.WaitUntilStopped(0), Is.True);
        }

        private ITransport Connect()
        {
            _client.Connect("127.0.0.1", _relay.Port);
            var link = Accept();
            Assert.That(link, Is.Not.Null, "the client did not connect");
            return link;
        }

        private ITransport Accept()
        {
            ITransport link = null;
            Until(() =>
            {
                _client.TryReceive(out _);
                _listener.Poll();
                return _listener.TryAccept(out link);
            });
            return link;
        }

        private static void Until(Func<bool> done)
        {
            var until = Environment.TickCount64 + WaitMs;
            while (!done() && Environment.TickCount64 < until)
            {
                Thread.Sleep(2);
            }
        }

        // Stands between one client and the host, and loses what the host says of the close.
        private sealed class LossyRelay : IDisposable
        {
            // LiteNetLib's packet kind is in the low five bits of the first byte.
            private const int KindBits = 0x1F;
            private const int DisconnectKind = 8;

            private readonly Socket _toClient = Open();
            private readonly Socket _toHost = Open();
            private readonly IPEndPoint _host;
            private volatile EndPoint _client;
            private volatile bool _isDone;

            public volatile int disconnectsToLose;

            public LossyRelay(int hostPort)
            {
                _host = new IPEndPoint(IPAddress.Loopback, hostPort);
                Run(_toClient, (packet, length, from) =>
                {
                    _client = from;
                    _toHost.SendTo(packet, length, SocketFlags.None, _host);
                });
                Run(_toHost, (packet, length, _) =>
                {
                    if ((packet[0] & KindBits) == DisconnectKind && disconnectsToLose > 0)
                    {
                        disconnectsToLose--;
                        return;
                    }

                    _toClient.SendTo(packet, length, SocketFlags.None, _client);
                });
            }

            public int Port => ((IPEndPoint)_toClient.LocalEndPoint).Port;

            public void Dispose()
            {
                _isDone = true;
                _toClient.Dispose();
                _toHost.Dispose();
            }

            private static Socket Open()
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return socket;
            }

            private void Run(Socket socket, Action<byte[], int, EndPoint> pass)
            {
                var thread = new Thread(() =>
                {
                    var packet = new byte[ushort.MaxValue];
                    while (!_isDone)
                    {
                        try
                        {
                            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                            var length = socket.ReceiveFrom(packet, ref from);
                            pass(packet, length, from);
                        }
                        catch (SocketException)
                        {
                            // Windows reports a packet that found its port closed.
                        }
                        catch (ObjectDisposedException)
                        {
                            return;
                        }
                    }
                }) { IsBackground = true };
                thread.Start();
            }
        }
    }
}
