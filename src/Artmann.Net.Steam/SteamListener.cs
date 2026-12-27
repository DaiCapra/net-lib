using System.Diagnostics.CodeAnalysis;
using Steamworks;

namespace Artmann.Net.Steam
{
    // The host's Steam side: players connect by Steam ID, Steam finds the way (direct or
    // through its relays) and the link is encrypted. Events arrive inside Poll, which also
    // reads the messages; SteamService.RunCallbacks must run before it.
    public class SteamListener : INetListener
    {
        // Players connect to this virtual port; Steam has no real port to forward.
        public const int VirtualPort = 0;

        private readonly SteamMessageReader _reader = new();
        private readonly Queue<ITransport> _accepted = new();
        private readonly Dictionary<uint, SteamLink> _links = new();
        private readonly NetLimits _limits;
        private HSteamListenSocket _socket = HSteamListenSocket.Invalid;
        private HSteamNetPollGroup _pollGroup = HSteamNetPollGroup.Invalid;

        // Held so Steam keeps calling it.
        private Callback<SteamNetConnectionStatusChangedCallback_t>? _status;

        // limits: null takes the defaults.
        public SteamListener(NetLimits? limits = null)
        {
            _limits = limits ?? new NetLimits();
        }

        // How fast each link sends at most, in bytes a second. Set it before Start, always over zero. Steam doesn't
        // measure the line. On a slow one set this a little under the uplink, or a world download offers more than the
        // line carries, and the players already in the game suffer. It is for each player: with several joining at
        // once, a part of the uplink.
        public int SendRateBytes { get; set; } = SteamLink.DefaultSendRateBytes;

        // False when Steam would not open the listen socket, or is not running.
        public bool Start()
        {
            try
            {
                var options = SteamLink.Options(_limits, SendRateBytes);
                _socket = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, options.Length, options);
                _pollGroup = SteamNetworkingSockets.CreatePollGroup();
            }
            catch (Exception exception) when (SteamLink.IsNoSteam(exception))
            {
                return false;
            }

            var isOpen = _socket != HSteamListenSocket.Invalid && _pollGroup != HSteamNetPollGroup.Invalid;
            if (!isOpen)
            {
                Stop();
                return false;
            }

            _status = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatusChanged);
            return true;
        }

        public void Poll()
        {
            if (_pollGroup != HSteamNetPollGroup.Invalid)
            {
                _reader.ReadAll(_pollGroup, _links);
            }

            foreach (var (connection, link) in _links)
            {
                link.HandOver();

                // Closed by the host (kick, ban, a bad frame) or lost.
                if (!link.IsConnected)
                {
                    _links.Remove(connection);
                }
            }
        }

        public void Flush()
        {
            foreach (var link in _links.Values)
            {
                link.Flush();
            }
        }

        public bool TryAccept([NotNullWhen(true)] out ITransport? link)
        {
            return _accepted.TryDequeue(out link);
        }

        public void Stop()
        {
            _status?.Dispose();
            _status = null;

            foreach (var link in _links.Values)
            {
                link.Close();
            }

            _links.Clear();
            _accepted.Clear();
            CloseSockets();
            _socket = HSteamListenSocket.Invalid;
            _pollGroup = HSteamNetPollGroup.Invalid;
        }

        // Steam may have shut down first, and closed them itself.
        private void CloseSockets()
        {
            try
            {
                if (_socket != HSteamListenSocket.Invalid)
                {
                    SteamNetworkingSockets.CloseListenSocket(_socket);
                }

                if (_pollGroup != HSteamNetPollGroup.Invalid)
                {
                    SteamNetworkingSockets.DestroyPollGroup(_pollGroup);
                }
            }
            catch (Exception exception) when (SteamLink.IsNoSteam(exception))
            {
            }
        }

        private void OnStatusChanged(SteamNetConnectionStatusChangedCallback_t status)
        {
            if (!status.m_info.m_hListenSocket.Equals(_socket))
            {
                return;
            }

            switch (status.m_info.m_eState)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                    Accept(status);
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    Announce(status.m_hConn);
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    Lose(status.m_hConn, status.m_info.m_eEndReason);
                    break;
            }
        }

        private void Accept(SteamNetConnectionStatusChangedCallback_t status)
        {
            var connection = status.m_hConn;
            var steamId = status.m_info.m_identityRemote.GetSteamID64();
            var isAccepted = steamId != 0
                && SteamNetworkingSockets.AcceptConnection(connection) == EResult.k_EResultOK
                && SteamNetworkingSockets.SetConnectionPollGroup(connection, _pollGroup);
            if (!isAccepted)
            {
                SteamNetworkingSockets.CloseConnection(connection, 0, "refused", false);
                return;
            }

            _links[connection.m_HSteamNetConnection] = new SteamLink(connection, steamId, _limits.maxClientMessageBytes, _limits.maxSnapshotBytes);
        }

        // Connected: from here the host may read and send.
        private void Announce(HSteamNetConnection connection)
        {
            if (_links.TryGetValue(connection.m_HSteamNetConnection, out var link))
            {
                _accepted.Enqueue(link);
            }
        }

        // The next Poll forgets the link.
        private void Lose(HSteamNetConnection connection, int endReason)
        {
            if (_links.TryGetValue(connection.m_HSteamNetConnection, out var link))
            {
                link.MarkDisconnected(endReason);
            }

            SteamNetworkingSockets.CloseConnection(connection, 0, null, false);
        }
    }
}
