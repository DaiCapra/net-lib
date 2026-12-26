namespace Artmann.Net.Tests
{
    // The host treats every frame from a client as hostile.
    public class HostHardeningTests : SessionTestBase
    {
        private const int OversizeFrameBytes = NetProtocol.MaxClientMessageBytes + 1;

        protected override string Password => "secret";

        [Test]
        public void Malformed_Frame_Closes_The_Peer_And_Does_Not_Throw()
        {
            var link = OpenLink();
            link.Send(new byte[] { (byte)NetMessageKind.Hello, 0xC1 });

            Frames(2);

            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Oversize_Frame_Closes_The_Peer()
        {
            var link = OpenLink();
            var frame = new byte[OversizeFrameBytes];
            frame[0] = (byte)NetMessageKind.Hello;
            link.Send(frame);

            Frames(2);

            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void Second_Hello_After_Wrong_Password_Is_Ignored()
        {
            var link = OpenLink();
            var challenge = ReadChallenge(link);
            SendHello(link, challenge, "nope");
            Frames(2);

            SendHello(link, challenge, Password);
            Frames(3);

            Assert.That(host.Players.Count, Is.EqualTo(1));
        }

        [Test]
        public void Address_In_Cooldown_Is_Refused_Even_With_The_Right_Password()
        {
            var first = Connect(password: "nope");
            FramesUntil(() => first.session.State == NetClientState.Refused);

            var second = Connect();
            FramesUntil(() => second.session.State == NetClientState.Refused);

            Assert.That(second.session.Refusal, Is.EqualTo(NetRefusal.WrongPassword));
            Assert.That(host.Players.Count, Is.EqualTo(1));
        }

        [Test]
        public void Name_Is_Stripped_Of_Tags_And_Cut_To_Length()
        {
            var link = OpenLink();
            var name = "<size=99>" + new string('a', 100) + "</size>";
            SendHello(link, ReadChallenge(link), Password, name);

            Frames(3);

            var joined = host.Players.Single(player => !player.isHost);
            Assert.That(joined.name, Does.Not.Contain("<").And.Not.Contain(">"));
            Assert.That(joined.name.Length, Is.LessThanOrEqualTo(24));
        }

        // The server's console finds a player by name, and trims what is typed.
        [Test]
        public void Name_Cut_At_A_Space_Does_Not_End_In_It()
        {
            var start = new string('a', new NetLimits().maxNameLength - 1);
            var link = OpenLink();
            SendHello(link, ReadChallenge(link), Password, start + " Smith");

            Frames(3);

            Assert.That(host.Players.Single(player => !player.isHost).name, Is.EqualTo(start));
        }

        [Test]
        public void Flooding_Client_Is_Closed()
        {
            var link = OpenLink();
            SendHello(link, ReadChallenge(link), Password);
            Frames(3);
            Assert.That(link.IsConnected, Is.True);

            var message = frames.Wrap(NetMessageKind.Message, new byte[] { 1 });
            for (var i = 0; i < PeerBudget.BurstFrames + 10; i++)
            {
                link.Send(message);
            }

            Frames(2);

            Assert.That(link.IsConnected, Is.False);
        }

        [Test]
        public void One_Address_Cannot_Hold_Every_Waiting_Slot()
        {
            var links = new List<ITransport>();
            for (var i = 0; i < 6; i++)
            {
                links.Add(OpenLink());
            }

            Frames(1);

            Assert.That(links[0].IsConnected, Is.True);
            Assert.That(links.Count(link => link.IsConnected), Is.LessThan(links.Count));
        }

        // Answers the host's challenge by hand, like ClientSession does.
        private void SendHello(ITransport link, ChallengeMessage challenge, string password, string name = "Hardening")
        {
            var proof = new PasswordProof();
            link.Send(frames.EncodePlain(NetMessageKind.Hello, Hello(name, proof.ProofOf(proof.KeyOf(password, challenge.salt), challenge.nonce))));
        }

        private ChallengeMessage ReadChallenge(ITransport link)
        {
            Frames(1);
            return frames.Decode<ChallengeMessage>(Received(link, NetMessageKind.Challenge).Single());
        }
    }
}
