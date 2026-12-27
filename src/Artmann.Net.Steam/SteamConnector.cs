using System.Diagnostics.CodeAnalysis;
using Steamworks;

namespace Artmann.Net.Steam
{
    // A client's Steam link to a host, found by the host's Steam ID. The client session drives
    // it through TryReceive, which reads Steam once per frame. Messages sent before the
    // connection is up wait and go out once it is. It connects once: the next connection takes a new
    // connector.
    public class SteamConnector : ITransport, INetStats
    {
        private readonly SteamMessageReader _reader = new();
        private readonly List<byte[]> _waiting = new();
        private readonly NetLimits _limits;
        private HSteamNetConnection _connection;
        private SteamLink? _link;
        private bool _isUsed;
        private bool _connected;

        // Steam was read this frame. The session reads until nothing is left, so the last, empty
        // read must not ask Steam again; it clears this for the next frame.
        private bool _isRead;

        // limits: null takes the defaults.
        public SteamConnector(NetLimits? limits = null)
        {
            _limits = limits ?? new NetLimits();
        }

        public bool IsConnected => _link is { IsConnected: true };
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        // How fast the link sends at most, in bytes a second. Set it before Connect, always over zero. Steam doesn't
        // measure the line: on a slow one set this a little under the uplink.
        public int SendRateBytes { get; set; } = SteamLink.DefaultSendRateBytes;

        public string Address => _link?.Address ?? "";

        public long BytesSent => _link?.BytesSent ?? 0;

        public long BytesReceived => _link?.BytesReceived ?? 0;

        public int RoundTripMs => _link?.RoundTripMs ?? 0;

        // False when Steam would not start the connection, or is not running; the link then stays closed.
        public bool Connect(ulong hostSteamId)
        {
            if (_isUsed)
            {
                throw new InvalidOperationException("This connector was used or closed already. Make a new one for each connection.");
            }

            _isUsed = true;
            try
            {
                var identity = new SteamNetworkingIdentity();
                identity.SetSteamID64(hostSteamId);
                var options = SteamLink.Options(_limits, SendRateBytes);
                _connection = SteamNetworkingSockets.ConnectP2P(ref identity, SteamListener.VirtualPort, options.Length, options);
            }
            catch (Exception exception) when (SteamLink.IsNoSteam(exception))
            {
                return false;
            }

            if (_connection.m_HSteamNetConnection == 0)
            {
                return false;
            }

            _link = new SteamLink(_connection, hostSteamId, _limits.maxHostMessageBytes, _limits.maxSnapshotBytes);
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

        // What still waits for the connection goes out when it is up.
        public void Flush()
        {
            if (_connected)
            {
                _link?.Flush();
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            if (_link == null)
            {
                message = null;
                return false;
            }

            if (!_isRead && _link.IsConnected)
            {
                Read(_link);
            }

            _isRead = _link.TryReceive(out message);
            return _isRead;
        }

        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            _isUsed = true;
            _link?.Close(reason);
        }

        // Messages first: what came before the host closed (a refusal) is still read.
        private void Read(SteamLink link)
        {
            _reader.ReadAll(_connection, link);
            ReadState(link);
            link.HandOver();
        }

        private void ReadState(SteamLink link)
        {
            if (!TryGetInfo(out var info))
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
                    RemoteCloseReason = SteamLink.ReasonOf(info.m_eEndReason);
                    End(link);
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None:
                    End(link);
                    break;
            }
        }

        // False also when Steam has shut down, and its connections with it.
        private bool TryGetInfo(out SteamNetConnectionInfo_t info)
        {
            try
            {
                return SteamNetworkingSockets.GetConnectionInfo(_connection, out info);
            }
            catch (Exception exception) when (SteamLink.IsNoSteam(exception))
            {
                info = default;
                return false;
            }
        }

        private void OnConnected(SteamLink link)
        {
            _connected = true;
            foreach (var message in _waiting)
            {
                link.Send(message);
            }

            _waiting.Clear();
        }

        // Read once more: the last messages can arrive with the close, after this frame's read, and closing
        // throws away what is unread.
        private void End(SteamLink link)
        {
            _reader.ReadAll(_connection, link);
            link.MarkDisconnected();
            SteamLink.CloseConnection(_connection, 0, null, false);
        }
    }
}
