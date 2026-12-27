using System.Diagnostics.CodeAnalysis;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // The host's UDP listener. Links come, fill and close only inside Poll.
    public class LiteNetListener : LiteNetSocket, INetListener
    {
        private readonly Queue<ITransport> _accepted = new();
        private readonly Dictionary<int, LiteNetPeerTransport> _links = new();
        private readonly string _key;
        private readonly NetLimits _limits;
        private readonly int _extraMessageBytes;

        // The key is the game's own word: a connector with another one is turned away, as are other programs on the port.
        // limits: null keeps the defaults. extraMessageBytes: what a message may be over them, for a link that wraps
        // this one and makes messages longer (SecureTransport.Overhead).
        public LiteNetListener(string key, NetLimits limits = null, int extraMessageBytes = 0)
            : base(limits ??= new NetLimits())
        {
            _key = key;
            _limits = limits;
            _extraMessageBytes = extraMessageBytes;
        }

        // Makes every listener local only, whatever Start is asked for. Test runs set it: a test
        // host runs from a new folder, and Windows would ask about each one.
        public static bool AlwaysLocal;

        // The port it listens on; useful when started on port 0 (any free port).
        public int Port => manager.LocalPort;

        public override int RoundTripMs
        {
            get
            {
                var worst = 0;
                foreach (var link in _links.Values)
                {
                    worst = Math.Max(worst, link.RoundTripMs);
                }

                return worst;
            }
        }

        // Local only binds the loopback addresses: only this machine can join, and Windows
        // doesn't ask to let it through the firewall.
        public bool Start(int port, bool localOnly = false)
        {
            return Open(port, localOnly || AlwaysLocal);
        }

        // Pays LiteNetLib's first-use costs (JIT, statics, the first socket) on a worker thread, so the first real Start
        // doesn't stall a frame. Binds loopback only, on a port the system picks, and stops at once.
        public static Task Warm()
        {
            return Task.Run(() =>
            {
                // Best effort: a failed warm-up is ignored, and the real Start pays the costs and reports its own errors.
                try
                {
                    var listener = new LiteNetListener("");
                    try
                    {
                        listener.Start(0, localOnly: true);
                    }
                    finally
                    {
                        listener.Stop();
                    }
                }
                catch (Exception)
                {
                }
            });
        }

        public void Poll()
        {
            manager.PollEvents();
            foreach (var link in _links.Values)
            {
                link.CheckQueue();
            }
        }

        public bool TryAccept([NotNullWhen(true)] out ITransport? link)
        {
            return _accepted.TryDequeue(out link);
        }

        public void Stop()
        {
            manager.Stop();
            _accepted.Clear();
            foreach (var link in _links.Values)
            {
                link.MarkDisconnected(NetDisconnectReason.Unknown);
            }

            _links.Clear();
        }

        protected override void OnConnectionRequest(ConnectionRequest request)
        {
            request.AcceptIfKey(_key);
        }

        protected override void OnPeerConnected(NetPeer peer)
        {
            var link = new LiteNetPeerTransport(peer, _limits.maxClientMessageBytes + _extraMessageBytes, _limits.maxSnapshotBytes);
            _links[peer.Id] = link;
            _accepted.Enqueue(link);
        }

        protected override void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (_links.Remove(peer.Id, out var link))
            {
                link.MarkDisconnected(ReasonOf(info));
            }
        }

        protected override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            if (_links.TryGetValue(peer.Id, out var link))
            {
                link.Receive(channel, reader.RawData, reader.Position, reader.AvailableBytes);
            }

            reader.Recycle();
        }
    }
}
