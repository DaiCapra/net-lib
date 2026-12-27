using System.Security.Cryptography;

namespace Artmann.Net.Server.Tests
{
    // The server's links are encrypted, and its key tells players it is the same server.
    public class SecureServerTests : ServerTestBase
    {
        [Test]
        public void Client_That_Knows_The_Key_Joins()
        {
            server.Listen();
            var link = OpenLink(setup.key.PublicKey);

            var client = Connect(link);
            Frames(() => client.State == NetClientState.Ready);

            Assert.That(link.IsSecured, Is.True);
            Assert.That(link.ServerKey, Is.EqualTo(setup.key.PublicKey));
        }

        [Test]
        public void Client_That_Knows_Another_Key_Leaves()
        {
            server.Listen();
            var link = OpenLink(SecureKey.Create().PublicKey);

            var client = Connect(link);
            Frames(() => client.State == NetClientState.Disconnected);

            Assert.That(link.IsServerKeyWrong, Is.True);
            Assert.That(game.Session.ClientCount, Is.Zero);
        }

        // It waits for a challenge it can read until the host's hello deadline.
        [Test]
        public void Plain_Client_Can_Not_Join()
        {
            server.Listen();

            var client = Connect(OpenPlainLink());
            Frames(() => client.State != NetClientState.Connecting);

            Assert.That(client.State, Is.EqualTo(NetClientState.Disconnected));
            Assert.That(game.Session.ClientCount, Is.Zero);
        }

        // As a game does it: any key the first time, and the same one from then on, also after a restart.
        [Test]
        public void Client_That_Remembers_The_Key_Joins_Again_After_A_Restart()
        {
            var known = new KnownServers(Path.Combine(folder, "known.json"));
            setup.key = ServerKeyFile.Load(folder);
            server.Listen();
            var first = OpenLink(known.KeyOf("server"));
            var client = Connect(first);
            Frames(() => client.State == NetClientState.Ready);
            known.Remember("server", first.ServerKey);
            server.StopListening();

            setup.key = ServerKeyFile.Load(folder);
            server.Listen();
            var again = Connect(OpenLink(known.KeyOf("server")));
            Frames(() => again.State == NetClientState.Ready);
        }

        [Test]
        public void Key_Is_Logged_Without_The_Secret()
        {
            server.Listen();

            var fingerprint = Convert.ToHexString(SHA256.HashData(setup.key.PublicKey))[..16].ToLowerInvariant();
            Assert.That(logger.lines, Has.Some.StartsWith($"Info The server's key is {fingerprint}."));
        }
    }
}
