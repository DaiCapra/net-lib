namespace Artmann.Net.Tests
{
    // A game's own limits in place of the defaults.
    public class NetLimitsTests : SessionTestBase
    {
        private const int MaxMessageBytes = 100;

        [SetUp]
        public void SetLimits()
        {
            Listen(new NetLimits
            {
                maxNameLength = 3,
                maxPendingPerAddress = 1,
                helloDeadlineSeconds = 60f,
                maxClientMessageBytes = MaxMessageBytes,
                snapshotPartBytes = 1,
            });
        }

        [Test]
        public void Name_Is_Cut_To_The_Set_Length()
        {
            Join();

            Assert.That(host.Players[1].name, Is.EqualTo("Cli"));
        }

        [Test]
        public void One_Address_Gets_The_Set_Number_Of_Waiting_Slots()
        {
            var first = OpenLink();
            var second = OpenLink();

            Frame();

            Assert.That(first.IsConnected, Is.True);
            Assert.That(second.IsConnected, Is.False);
        }

        [Test]
        public void Waiting_Peer_Is_Closed_At_The_Set_Deadline()
        {
            var link = OpenLink();
            Frame();

            Frame(59f);
            Assert.That(link.IsConnected, Is.True);

            Frame(1f);
            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Refused_Peer_Without_Grace_Is_Closed_At_Once()
        {
            Listen(new NetLimits { refusedGraceSeconds = 0f });
            var link = OpenLink();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, new HelloMessage()));

            Frame();

            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Message_Over_The_Set_Size_Closes_The_Client()
        {
            var client = Join();
            client.session.SendMessage(new byte[MaxMessageBytes - 1]);
            Frame();
            Assert.That(client.session.State, Is.EqualTo(NetClientState.Joined));

            client.session.SendMessage(new byte[MaxMessageBytes]);
            Frame();

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        [Test]
        public void World_Goes_Out_In_Parts_Of_The_Set_Size()
        {
            game.value = 0x01020304;
            var link = OpenLink();
            Frame();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello("Parts")));

            Frame();

            Assert.That(Received(link, NetMessageKind.SnapshotPart).Count, Is.EqualTo(4));
        }

        // The UDP link's frame is 64 KB. A part that spills into a second one halves the download's speed.
        [Test]
        public void Part_That_Does_Not_Compress_Fits_In_One_Frame_Of_The_Link()
        {
            const int linkFrameBytes = 64 * 1024;
            const int sealedBytes = 16;
            var world = new byte[1024 * 1024];
            new Random(1).NextBytes(world);

            var part = PartAssembly.Split(world, new NetLimits().snapshotPartBytes).First();
            var message = frames.Encode(NetMessageKind.SnapshotPart, part);

            Assert.That(new MessageSplitter(linkFrameBytes, int.MaxValue).FrameCount(message.Length + sealedBytes), Is.EqualTo(1));
        }

        [Test]
        public void Client_Refuses_A_World_Over_Its_Set_Size()
        {
            var client = Connect(limits: new NetLimits { maxSnapshotBytes = 3 });

            FramesUntil(() => client.session.State == NetClientState.Disconnected);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
        }

        [Test]
        public void Host_Counts_As_Silent_After_The_Set_Time()
        {
            var client = Connect(limits: new NetLimits { hostSilentAfter = 10f });
            FramesUntil(() => client.session.State == NetClientState.Ready);
            client.session.LoadWorld();

            client.session.Update(0f);
            client.session.Update(9f);
            Assert.That(client.session.IsHostSilent, Is.False);

            client.session.Update(1f);
            Assert.That(client.session.IsHostSilent, Is.True);
        }
    }
}
