using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using LiteNetLib;

namespace Artmann.Net.LiteNet
{
    // The host's UDP listener. Links come, fill and close only inside Poll. After Stop its socket can stay open a
    // moment longer, for the players to hear of the close.
    public class LiteNetListener : LiteNetSocket, INetListener
    {
        // How long Start waits, at most, for a listener that is still closing its socket: CloseWaitMs, and the time
        // LiteNetLib's threads take to end.
        private const int StartWaitMs = 5000;

        // The sockets still open after Stop, in this process: each port, and what completes once it is free.
        private static readonly ConcurrentDictionary<int, Task> _closing = new();

        private readonly Queue<ITransport> _accepted = new();
        private readonly Dictionary<int, LiteNetPeerTransport> _links = new();
        private readonly string _key;
        private readonly NetLimits _limits;
        private readonly int _extraMessageBytes;

        // Set by a Stop that left the socket open for a moment, until the next Start. It completes once the socket is
        // closed. Until then the manager belongs to the task that waits for it, and the game's thread keeps away.
        private Task _stopped;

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
        // doesn't ask to let it through the firewall. Waits for a listener of this process that was stopped and still
        // holds the port (about a second at most), so a lobby can be hosted again right away.
        public bool Start(int port, bool localOnly = false)
        {
            if (_stopped != null)
            {
                if (!_stopped.Wait(StartWaitMs))
                {
                    return false;
                }

                _stopped = null;
            }

            if (_closing.TryGetValue(port, out var closing))
            {
                closing.Wait(StartWaitMs);
            }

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
            if (_stopped != null)
            {
                return;
            }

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

        // The links are closed and nothing more is accepted at once. The socket closes off the game's thread, when
        // every player has heard or after CloseWaitMs: the packet that tells them can get lost. Nobody to tell: at once.
        public void Stop()
        {
            _accepted.Clear();
            foreach (var link in _links.Values)
            {
                link.MarkDisconnected(NetDisconnectReason.Unknown);
            }

            _links.Clear();
            if (_stopped != null || !manager.IsRunning)
            {
                return;
            }

            // Those the session closed keep the reason it gave.
            manager.DisconnectAll();
            if (IsAnyoneToTell())
            {
                StopOnceHeard();
            }
            else
            {
                manager.Stop();
            }
        }

        // Blocks until the socket of a stopped listener is closed and its port is free. False when that takes longer,
        // or it wasn't stopped.
        public bool WaitUntilStopped(int timeoutMs)
        {
            return (_stopped == null || _stopped.Wait(timeoutMs)) && !manager.IsRunning;
        }

        // LiteNetLib's own threads send the disconnect again and hear the answer to it, without a poll.
        private bool IsAnyoneToTell()
        {
            return manager.GetPeersCount(ConnectionState.ShutdownRequested) > 0;
        }

        private void StopOnceHeard()
        {
            var port = Port;
            var stopped = new TaskCompletionSource();
            _stopped = stopped.Task;
            _closing[port] = stopped.Task;
            _ = Task.Run(async () =>
            {
                try
                {
                    var until = Environment.TickCount64 + CloseWaitMs;
                    while (IsAnyoneToTell() && Environment.TickCount64 < until)
                    {
                        await Task.Delay(CloseCheckMs);
                    }

                    // Takes out the requests that came meanwhile: the manager would remember them past a restart, and
                    // never announce those players again.
                    manager.PollEvents();
                    manager.Stop();
                }
                finally
                {
                    _closing.TryRemove(new KeyValuePair<int, Task>(port, stopped.Task));
                    stopped.SetResult();
                }
            });
        }

        protected override void OnConnectionRequest(ConnectionRequest request)
        {
            // Without a word: a client that goes on asking finds the next listener on the port.
            if (_stopped != null)
            {
                request.RejectForce();
                return;
            }

            request.AcceptIfKey(_key);
        }

        protected override void OnPeerConnected(NetPeer peer)
        {
            // Accepted in the last poll before Stop, which closed it.
            if (_stopped != null)
            {
                return;
            }

            var link = new LiteNetPeerTransport(peer, MessageLimit(_limits.maxClientMessageBytes, _extraMessageBytes), _limits.maxSnapshotBytes);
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
