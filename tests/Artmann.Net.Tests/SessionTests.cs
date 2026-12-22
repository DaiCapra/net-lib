namespace Artmann.Net.Tests
{
    public class SessionTests : SessionTestBase
    {
        [Test]
        public void Joiner_Gets_The_World_Then_Updates()
        {
            game.value = 3;
            var client = Join();
            Assert.That(client.game.value, Is.EqualTo(3));

            game.value = 8;
            Frame();

            Assert.That(client.game.log, Is.EqualTo(new[] { "snapshot 3", "update 8" }));
        }

        [Test]
        public void Reply_Follows_The_Update_With_Its_Result()
        {
            // No round is due: the reply alone sends the update.
            host.sendInterval = Never;
            var client = Join();
            client.game.log.Clear();

            client.session.Send(7, new byte[] { 5 });
            Frame();

            Assert.That(client.game.log, Is.EqualTo(new[] { "update 5", "reply 7" }));
            Assert.That(game.log, Is.EqualTo(new[] { "command 1" }));
        }

        [Test]
        public void Quiet_Host_Is_Not_Silent()
        {
            var client = Join();
            client.game.log.Clear();

            for (var i = 0; i < 10; i++)
            {
                Frame(0.5f);
            }

            Assert.That(client.game.log, Is.Empty);
            Assert.That(client.session.IsHostSilent, Is.False);
        }

        [Test]
        public void Messages_Go_Both_Ways()
        {
            var first = Join();
            var second = Join();
            first.game.log.Clear();
            second.game.log.Clear();

            host.Send(first.session.PlayerId, new byte[] { 9 });
            host.SendAll(new byte[] { 2 });
            second.session.SendMessage(new byte[] { 4 });
            Frame();

            Assert.That(first.game.log, Is.EqualTo(new[] { "message 9", "message 2" }));
            Assert.That(second.game.log, Is.EqualTo(new[] { "message 2" }));
            Assert.That(game.log, Is.EqualTo(new[] { "message 2:4" }));
        }

        [Test]
        public void Message_Sent_With_The_World_Waits_For_It()
        {
            host.WorldSent += playerId => host.Send(playerId, new byte[] { 1 });
            var client = Connect();
            FramesUntil(() => client.session.State == NetClientState.Ready);
            Frame();
            Assert.That(client.game.log, Is.Empty);

            Assert.That(client.session.LoadWorld(), Is.True);

            Assert.That(client.game.log, Is.EqualTo(new[] { "snapshot 0", "message 1" }));
        }

        // The number goes 1, 2, 1 while a player joins at 2. Had the others not got their update first, the
        // game would see 1 again against the 1 it last sent, send nothing, and leave the joiner at 2.
        [Test]
        public void Joiner_Starts_Where_The_Stream_Stands()
        {
            host.sendInterval = Never;
            var first = Join();
            game.value = 1;
            Frame(Never);
            Assert.That(first.game.value, Is.EqualTo(1));

            game.value = 2;
            var second = Join();
            Assert.That(first.game.value, Is.EqualTo(2));
            Assert.That(second.game.value, Is.EqualTo(2));

            game.value = 1;
            Frame(Never);

            Assert.That(first.game.value, Is.EqualTo(1));
            Assert.That(second.game.value, Is.EqualTo(1));
        }

        [Test]
        public void Other_Game_Is_Refused()
        {
            var client = Connect(fingerprint: 2);
            FramesUntil(() => client.session.State == NetClientState.Refused);

            Assert.That(client.session.Refusal, Is.EqualTo(NetRefusal.VersionMismatch));
            Assert.That(client.session.HostVersion, Is.EqualTo("1.0"));
        }

        [Test]
        public void Game_That_Fails_On_A_Command_Closes_Only_That_Player()
        {
            var bad = Join();
            var good = Join();

            bad.session.Send(1, Array.Empty<byte>());
            Frame();
            Frame();

            Assert.That(bad.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(good.session.State, Is.EqualTo(NetClientState.Joined));
            Assert.That(host.Players.Count, Is.EqualTo(2));
        }

        // A host can send anything. 0xC1 is never valid MessagePack.
        [Test]
        public void Garbage_Frame_From_Host_Disconnects_Without_Throwing()
        {
            LoopbackTransport.CreatePair(out var hostEnd, out var clientEnd);
            var session = new ClientSession(new CounterGame());
            session.Connect(clientEnd, new HelloMessage { protocol = NetProtocol.Version, name = "Garbage" }, "");
            hostEnd.Send(new byte[] { (byte)NetMessageKind.Welcome, 0xC1 });

            session.Update(0f);

            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
        }
    }
}
