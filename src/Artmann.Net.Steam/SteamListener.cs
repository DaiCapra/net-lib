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
        private readonly List<uint> _closed = new();
        private HSteamListenSocket _socket = HSteamListenSocket.Invalid;
        private HSteamNetPollGroup _pollGroup = HSteamNetPollGroup.Invalid;

        // Held so Steam keeps calling it.
        private Callback<SteamNetConnectionStatusChangedCallback_t>? _status;

        private readonly int _maxMessageBytes;

        // limits: null takes the defaults.
        public SteamListener(NetLimits? limits = null)
        {
            _maxMessageBytes = (limits ?? new NetLimits()).maxClientMessageBytes;
        }

        // False when Steam would not open the listen socket.
        public bool Start()
        {
            var options = SteamLink.Options();
            _socket = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, options.Length, options);
            _pollGroup = SteamNetworkingSockets.CreatePollGroup();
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
            ReadMessages();
            FlushLinks();
            ForgetClosedLinks();
        }

        private void FlushLinks()
        {
            foreach (var link in _links.Values)
            {
                link.Flush();
            }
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
            _status?.Dispose();
            _status = null;

            foreach (var link in _links.Values)
            {
                link.Close();
            }

            _links.Clear();
            _accepted.Clear();

            if (_socket != HSteamListenSocket.Invalid)
            {
                SteamNetworkingSockets.CloseListenSocket(_socket);
                _socket = HSteamListenSocket.Invalid;
            }

            if (_pollGroup != HSteamNetPollGroup.Invalid)
            {
                SteamNetworkingSockets.DestroyPollGroup(_pollGroup);
                _pollGroup = HSteamNetPollGroup.Invalid;
            }
        }

        private void ReadMessages()
        {
            if (_pollGroup != HSteamNetPollGroup.Invalid)
            {
                _reader.ReadAll(_pollGroup, _links);
            }
        }

        // Links the host closed (kick, ban, a bad frame) or the player lost.
        private void ForgetClosedLinks()
        {
            _closed.Clear();
            foreach (var pair in _links)
            {
                if (!pair.Value.IsConnected)
                {
                    _closed.Add(pair.Key);
                }
            }

            foreach (var key in _closed)
            {
                _links.Remove(key);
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
                    Lose(status.m_hConn);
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

            _links[connection.m_HSteamNetConnection] = new SteamLink(connection, steamId, _maxMessageBytes);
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
        private void Lose(HSteamNetConnection connection)
        {
            if (_links.TryGetValue(connection.m_HSteamNetConnection, out var link))
            {
                link.MarkDisconnected();
            }

            SteamNetworkingSockets.CloseConnection(connection, 0, null, false);
        }
    }
}
