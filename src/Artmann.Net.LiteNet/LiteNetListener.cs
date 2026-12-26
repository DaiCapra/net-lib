using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading.Tasks;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // The host's UDP listener. Events arrive only inside Poll, on the caller's thread.
    public class LiteNetListener : LiteNetEvents, INetListener, INetStats
    {
        private readonly NetManager _manager;
        private readonly Queue<ITransport> _accepted = new();
        private readonly Dictionary<int, LiteNetPeerTransport> _links = new();
        private readonly string _key;
        private readonly NetLimits _limits;

        // The key is the game's own word: a connector with another one is turned away, as are other programs on the port.
        // limits: null keeps the defaults.
        public LiteNetListener(string key, NetLimits limits = null)
        {
            _key = key;
            _limits = limits ?? new NetLimits();
            _manager = new NetManager(this)
            {
                EnableStatistics = true,
                DisconnectTimeout = _limits.disconnectTimeoutMs,
                ChannelsCount = ChannelStripes.Channels,
            };
        }

        // Makes every listener local only, whatever Start is asked for. Test runs set it: a test
        // host runs from a new folder, and Windows would ask about each one.
        public static bool AlwaysLocal;

        // The port it listens on; useful when started on port 0 (any free port).
        public int Port => _manager.LocalPort;

        public long BytesSent => _manager.Statistics.BytesSent;

        public long BytesReceived => _manager.Statistics.BytesReceived;

        public int RoundTripMs
        {
            get
            {
                var worst = 0;
                foreach (var link in _links.Values)
                {
                    if (link.RoundTripMs > worst)
                    {
                        worst = link.RoundTripMs;
                    }
                }

                return worst;
            }
        }

        // Local only binds the loopback addresses: only this machine can join, and Windows
        // doesn't ask to let it through the firewall.
        public bool Start(int port, bool localOnly = false)
        {
            if (localOnly || AlwaysLocal)
            {
                return _manager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, port);
            }

            return _manager.Start(port);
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
            _manager.PollEvents();
        }

        // Every peer's queued sends go out now, not at the manager's next update.
        public void Flush()
        {
            _manager.TriggerUpdate();
        }

        public bool TryAccept([NotNullWhen(true)] out ITransport? link)
        {
            if (_accepted.Count == 0)
            {
                link = null;
                return false;
            }

            link = _accepted.Dequeue();
            return true;
        }

        public void Stop()
        {
            _manager.Stop();
            _accepted.Clear();
            _links.Clear();
        }

        public override void OnConnectionRequest(ConnectionRequest request)
        {
            request.AcceptIfKey(_key);
        }

        public override void OnPeerConnected(NetPeer peer)
        {
            var link = new LiteNetPeerTransport(peer, _limits.maxClientMessageBytes);
            _links[peer.Id] = link;
            _accepted.Enqueue(link);
        }

        public override void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (_links.TryGetValue(peer.Id, out var link))
            {
                link.MarkDisconnected();
                _links.Remove(peer.Id);
            }
        }

        public override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            if (_links.TryGetValue(peer.Id, out var link))
            {
                link.Receive(channel, reader.RawData, reader.Position, reader.AvailableBytes);
            }

            reader.Recycle();
        }
    }
}
