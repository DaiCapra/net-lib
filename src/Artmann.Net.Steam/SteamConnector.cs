using System.Diagnostics.CodeAnalysis;
using Steamworks;

namespace Artmann.Net.Steam
{
    // A client's Steam link to a host, found by the host's Steam ID. The client session drives
    // it through TryReceive, which reads Steam once per frame. Messages sent before the
    // connection is up wait and go out once it is.
    public class SteamConnector : ITransport, INetStats
    {
        private readonly SteamMessageReader _reader = new();
        private readonly List<byte[]> _waiting = new();
        private HSteamNetConnection _connection;
        private SteamLink? _link;
        private bool _connected;

        // Steam was read this frame. An empty read ends the frame's reads and clears it.
        private bool _isRead;

        private readonly int _maxMessageBytes;

        // limits: null takes the defaults.
        public SteamConnector(NetLimits? limits = null)
        {
            _maxMessageBytes = (limits ?? new NetLimits()).maxHostMessageBytes;
        }

        public bool IsConnected => _link is { IsConnected: true };
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        public string Address => _link?.Address ?? "";

        public long BytesSent => _link?.BytesSent ?? 0;

        public long BytesReceived => _link?.BytesReceived ?? 0;

        public int RoundTripMs => _link?.RoundTripMs ?? 0;

        // False when Steam would not start the connection; the link then stays closed.
        public bool Connect(ulong hostSteamId)
        {
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID64(hostSteamId);
            var options = SteamLink.Options();
            _connection = SteamNetworkingSockets.ConnectP2P(ref identity, SteamListener.VirtualPort, options.Length, options);
            if (_connection.m_HSteamNetConnection == 0)
            {
                return false;
            }

            _link = new SteamLink(_connection, hostSteamId, _maxMessageBytes);
            return true;
        }

        public void Send(byte[] message)
        {
            if (_link is not { IsConnected: true } link)
            {
                return;
            }

            if (_connected)
            {
                link.Send(message);
            }
            else
            {
                _waiting.Add(message);
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            if (_link == null)
            {
                message = null;
                return false;
            }

            ReadOncePerFrame(_link);
            var isReceived = _link.TryReceive(out message);
            if (!isReceived)
            {
                // The frame's reads are done: the next one asks Steam again.
                _isRead = false;
            }

            return isReceived;
        }

        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            _link?.Close(reason);
        }

        // The session reads until nothing is left, so the last, empty read must not ask Steam
        // again. Messages first: what came before the host closed (a refusal) is still read.
        private void ReadOncePerFrame(SteamLink link)
        {
            if (_isRead || !link.IsConnected)
            {
                return;
            }

            _isRead = true;
            _reader.ReadAll(_connection, link);
            ReadState(link);
            link.Flush();
        }

        private void ReadState(SteamLink link)
        {
            if (!SteamNetworkingSockets.GetConnectionInfo(_connection, out var info))
            {
                End(link);
                return;
            }

            switch (info.m_eState)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    OnConnected(link);
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                    var reason = info.m_eEndReason - SteamLink.CloseReasonBase;
                    if (reason > (int)NetDisconnectReason.Unknown && reason <= byte.MaxValue
                        && Enum.IsDefined(typeof(NetDisconnectReason), (byte)reason))
                    {
                        RemoteCloseReason = (NetDisconnectReason)reason;
                    }
                    End(link);
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None:
                    End(link);
                    break;
            }
        }

        private void OnConnected(SteamLink link)
        {
            if (_connected)
            {
                return;
            }

            _connected = true;
            foreach (var message in _waiting)
            {
                link.Send(message);
            }

            _waiting.Clear();
        }

        private void End(SteamLink link)
        {
            link.MarkDisconnected();
            SteamNetworkingSockets.CloseConnection(_connection, 0, null, false);
        }
    }
}
