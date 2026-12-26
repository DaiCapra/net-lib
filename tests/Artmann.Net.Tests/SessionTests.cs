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

        // The update of this frame is written already, so the second reply waits for the next.
        [Test]
        public void Reply_Inside_Reply_Sent_Follows_The_Next_Update()
        {
            host.sendInterval = Never;
            var client = Join();
            client.game.log.Clear();
            host.ReplySent += (playerId, request) =>
            {
                if (request == 7)
                {
                    game.value++;
                    host.Reply(playerId, 8, Array.Empty<byte>());
                }
            };

            client.session.Send(7, new byte[] { 5 });
            Frame();
            Assert.That(client.game.log, Is.EqualTo(new[] { "update 5", "reply 7" }));

            Frame();
            Assert.That(client.game.log, Is.EqualTo(new[] { "update 5", "reply 7", "update 6", "reply 8" }));

            Frame();
            Assert.That(client.game.log.Count, Is.EqualTo(4), "each reply goes out once");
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

        [Test]
        public void Update_The_Game_Cannot_Apply_Ends_The_Session_Out_Of_Sync()
        {
            var bad = Join();
            var good = Join();
            var ends = Ends(bad);
            bad.game.failsUpdates = true;

            game.value = 5;
            FramesUntil(() => bad.session.State == NetClientState.Disconnected, 10);

            Assert.That(ends, Is.EqualTo(new[] { "OutOfSync lost" }));
            Assert.That(good.game.value, Is.EqualTo(5));
            Assert.That(good.session.State, Is.EqualTo(NetClientState.Joined));
        }

        [Test]
        public void Update_The_Game_Throws_On_Ends_The_Session_Out_Of_Sync()
        {
            var client = Join();
            var ends = Ends(client);
            client.game.throwsOnUpdates = true;

            game.value = 5;
            FramesUntil(() => client.session.State == NetClientState.Disconnected, 10);

            Assert.That(ends, Is.EqualTo(new[] { "OutOfSync lost" }));
        }

        [Test]
        public void Client_Out_Of_Sync_Tells_The_Host_Why_It_Closes()
        {
            LoopbackTransport.CreatePair(out var hostEnd, out var clientEnd);
            var session = new ClientSession(new CounterGame { failsUpdates = true });
            session.Connect(clientEnd, new HelloMessage { protocol = NetProtocol.Version, name = "Client" }, "");
            hostEnd.Send(frames.Wrap(NetMessageKind.Update, new byte[] { 1 }));

            session.Update(0f);

            Assert.That(session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(hostEnd.RemoteCloseReason, Is.EqualTo(NetDisconnectReason.OutOfSync));
        }

        // The host's game loaded another world: nobody can be brought there by updates.
        [Test]
        public void Resync_Sends_The_Players_With_The_World_To_Join_Again()
        {
            var first = Join();
            var second = Join();
            var firstEnds = Ends(first);
            var secondEnds = Ends(second);

            game.value = 70;
            host.Resync();
            FramesUntil(() => host.Players.Count == 1, 10);

            Assert.That(firstEnds, Is.EqualTo(new[] { "OutOfSync lost" }));
            Assert.That(secondEnds, Is.EqualTo(new[] { "OutOfSync lost" }));
            Assert.That(first.game.value, Is.EqualTo(0), "no update on the way out");

            var again = Join();
            Assert.That(again.game.value, Is.EqualTo(70));
        }

        // The world it gets when its turn comes is the new one.
        [Test]
        public void Resync_Leaves_A_Player_Still_Waiting_For_The_World()
        {
            host.OpenLobby();
            var waiting = Connect();
            FramesUntil(() => waiting.session.State == NetClientState.Lobby);

            game.value = 70;
            host.Resync();
            host.StartGame();
            FramesUntil(() => waiting.session.State == NetClientState.Ready);

            Assert.That(waiting.session.LoadWorld(), Is.True);
            Assert.That(waiting.game.value, Is.EqualTo(70));
        }

        // The frame after a long load, with the host's frames waiting.
        [Test]
        public void Long_Client_Frame_With_Host_Frames_Waiting_Is_Not_Silence()
        {
            var client = Join();
            var silences = 0;
            client.session.HostSilent += () => silences++;
            host.Update(0f);

            client.session.Update(5f);
            Assert.That(silences, Is.Zero);

            client.session.Update(5f);
            Assert.That(silences, Is.EqualTo(1));
        }

        [Test]
        public void World_With_A_Held_Update_That_Fails_Is_Not_Loaded()
        {
            var client = Connect();
            FramesUntil(() => client.session.State == NetClientState.Ready);
            game.value = 5;
            Frame();
            client.game.failsUpdates = true;
            var ends = Ends(client);

            Assert.That(client.session.LoadWorld(), Is.False);

            Assert.That(client.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(ends, Is.EqualTo(new[] { "OutOfSync lost" }));
        }

        [Test]
        public void Game_That_Fails_On_An_Update_Closes_Only_That_Player()
        {
            var bad = Join();
            var good = Join();
            var isThrown = false;
            game.called = callback =>
            {
                if (callback == nameof(INetHostGame.WriteUpdate) && !isThrown)
                {
                    isThrown = true;
                    throw new InvalidOperationException("No such player.");
                }
            };

            game.value = 5;
            Frame();

            Assert.That(bad.session.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(good.game.value, Is.EqualTo(5));
        }

        [Test]
        public void Player_Is_Gone_Also_When_Player_Left_Throws()
        {
            var client = Join();
            host.PlayerLeft += (_, _) => throw new InvalidOperationException();
            client.session.Disconnect();

            Assert.Throws<InvalidOperationException>(() => Frame());

            Assert.That(host.Players.Count, Is.EqualTo(1));
        }

        private static List<string> Ends(Client client)
        {
            var ends = new List<string>();
            client.session.Disconnected += (_, reason, lost) => ends.Add($"{reason} {(lost ? "lost" : "left")}");
            return ends;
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
