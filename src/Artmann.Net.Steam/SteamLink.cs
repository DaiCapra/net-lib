using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Steamworks;

namespace Artmann.Net.Steam
{
    // One Steam connection as an ITransport. Messages over Steam's size limit go out in
    // several frames (MessageSplitter) and are put back together on the way in. The address
    // is the other player's Steam ID, so bans and cooldowns follow the account.
    // Steam takes only so much unsent data per connection; what doesn't fit waits in a
    // backlog that HandOver gives it as it sends.
    public class SteamLink : ITransport
    {
        // A NetDisconnectReason travels as Steam's end reason, counted from here.
        private const int CloseReasonBase = (int)ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_App_Min;

        // Give snapshots more room in Steam's send queue. The backlog handles overflow.
        private const int SendBufferBytes = 16 * 1024 * 1024;

        // Steam took nothing of a waiting backlog for this long: the player has stopped reading, and the link closes.
        // Long enough for one frame on a very slow line.
        public const int StallMs = 60 * 1000;

        // What one link sends at most, in bytes a second (SendRateBytes on the listener and the connector).
        public const int DefaultSendRateBytes = 4 * 1024 * 1024;

        // The backlog holds a whole world, sent at once, and this much more. Past that the link closes.
        private const int BacklogRoomBytes = 64 * 1024 * 1024;

        private readonly HSteamNetConnection _connection;
        private readonly MessageSplitter _splitter;
        private readonly Queue<byte[]> _inbox = new();

        // Frames Steam had no room for yet, in order. Later frames wait behind them.
        private readonly Queue<byte[]> _backlog = new();
        private readonly long _maxBacklogBytes;
        private long _backlogBytes;

        // When Steam last took a frame, or the backlog began.
        private long _movedAt;

        // One outgoing frame at a time; Steam copies it when sending.
        private readonly byte[] _frame;
        private bool _closed;

        // Steam says the connection has ended, but not here why: nothing more is sent, and whoever reads the
        // connection's state closes the link with the reason.
        private bool _isLost;

        // maxReceiveBytes: the largest message the other side may send this one
        // (NetLimits.maxClientMessageBytes on the host, maxHostMessageBytes on a client).
        // maxWorldBytes: the largest world that may wait to be sent (NetLimits.maxSnapshotBytes).
        public SteamLink(HSteamNetConnection connection, ulong steamId, int maxReceiveBytes, int maxWorldBytes = PartAssembly.MaxBytes)
        {
            _connection = connection;
            _maxBacklogBytes = (long)maxWorldBytes + BacklogRoomBytes;
            _splitter = new MessageSplitter(MessageSplitter.DefaultLimit, maxReceiveBytes);
            _frame = new byte[_splitter.Limit];
            Address = steamId.ToString();
        }

        public bool IsConnected => !_closed;
        public NetDisconnectReason RemoteCloseReason { get; private set; }

        public string Address { get; }

        public long BytesSent { get; private set; }

        public long BytesReceived { get; private set; }

        public int RoundTripMs
        {
            get
            {
                try
                {
                    var status = new SteamNetConnectionRealTimeStatus_t();
                    var lane = new SteamNetConnectionRealTimeLaneStatus_t();
                    var isRead = SteamNetworkingSockets.GetConnectionRealTimeStatus(_connection, ref status, 0, ref lane) == EResult.k_EResultOK;
                    return isRead ? status.m_nPing : 0;
                }
                catch (Exception exception) when (IsNoSteam(exception))
                {
                    return 0;
                }
            }
        }

        // The options for a listen socket or a connection: its links get these too. The send rate goes to both ends of
        // Steam's: it takes the same for both as a fixed rate, and can take zero as its slowest one (1 KB/s) instead
        // of as no limit.
        public static SteamNetworkingConfigValue_t[] Options(NetLimits limits, int sendRateBytes = DefaultSendRateBytes)
        {
            return new[]
            {
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize, SendBufferBytes),
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, sendRateBytes),
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, sendRateBytes),
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_TimeoutConnected, limits.disconnectTimeoutMs),
            };
        }

        // What Steamworks.NET throws when the Steam API isn't running, or its dll isn't there.
        internal static bool IsNoSteam(Exception exception)
        {
            return exception is InvalidOperationException or DllNotFoundException;
        }

        public void Send(byte[] message)
        {
            var count = _splitter.FrameCount(message.Length);
            for (var i = 0; i < count && !_closed && !_isLost; i++)
            {
                var length = _splitter.WriteFrame(message, i, _frame);
                var isSent = _backlog.Count == 0 && TrySend(_frame, length);
                if (!isSent && !_closed && !_isLost)
                {
                    Hold(length);
                }
            }
        }

        // Steam keeps a small message back for a moment, to send more with it; this sends it now.
        public void Flush()
        {
            HandOver();
            if (!_closed && !_isLost)
            {
                FlushInSteam();
            }
        }

        // Hands waiting frames to Steam as it makes room. Call every frame.
        internal void HandOver()
        {
            while (!_closed && !_isLost && _backlog.TryPeek(out var frame) && TrySend(frame, frame.Length))
            {
                _backlogBytes -= _backlog.Dequeue().Length;
            }

            if (!_closed && _backlog.Count > 0 && NowMs - _movedAt > StallMs)
            {
                Close();
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            return _inbox.TryDequeue(out message);
        }

        // Lets what is still being sent go out first, so a refusal reaches the player. Not when the host stops: its
        // listen socket closes right after, and would cut off a link that still waits, with its reason unsent.
        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            var isHostStopping = reason is NetDisconnectReason.LobbyClosed or NetDisconnectReason.HostClosed or NetDisconnectReason.StartFailed;

            // What still waits goes to Steam before the linger, so a refusal still arrives.
            while (!isHostStopping && _backlog.TryPeek(out var frame) && SendToSteam(frame, frame.Length) == EResult.k_EResultOK)
            {
                BytesSent += _backlog.Dequeue().Length;
            }

            ClearBacklog();
            var code = reason == NetDisconnectReason.Unknown ? 0 : CloseReasonBase + (int)reason;
            CloseInSteam(code, linger: !isHostStopping);
        }

        // The reason in the far end's Close. Unknown for Steam's own end reasons.
        internal static NetDisconnectReason ReasonOf(int endReason)
        {
            var reason = endReason - CloseReasonBase;
            var isOurs = reason is >= 0 and <= byte.MaxValue && Enum.IsDefined((NetDisconnectReason)reason);
            return isOurs ? (NetDisconnectReason)reason : NetDisconnectReason.Unknown;
        }

        // The other end closed it, or the link broke: Steam has already ended the connection, with this end
        // reason. It counts only if the far end closed first.
        public void MarkDisconnected(int endReason = 0)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            RemoteCloseReason = ReasonOf(endReason);
            ClearBacklog();
        }

        // The first `length` bytes of `frame` came off the wire (the buffer is reused).
        // Anything that isn't ours closes the link, and what came behind it is not read.
        public void OnFrame(byte[] frame, int length)
        {
            if (_closed)
            {
                return;
            }

            BytesReceived += length;

            var result = _splitter.Join(frame, length, out var message);
            if (result == SplitResult.Message)
            {
                _inbox.Enqueue(message);
            }
            else if (result == SplitResult.Invalid)
            {
                Close();
            }
        }

        // Only a frame accepted by Steam counts as sent. A full buffer lets the caller retry.
        private bool TrySend(byte[] buffer, int length)
        {
            var result = SendToSteam(buffer, length);
            if (result == EResult.k_EResultOK)
            {
                BytesSent += length;
                _movedAt = NowMs;
                return true;
            }

            // The far end closed it. Closing here too would lose its reason and what it sent last.
            if (result == EResult.k_EResultNoConnection)
            {
                _isLost = true;
                ClearBacklog();
            }
            else if (result != EResult.k_EResultLimitExceeded)
            {
                Close();
            }

            return false;
        }

        // The clock of StallMs. Virtual, like the calls to Steam below, for tests without Steam.
        protected virtual long NowMs => Environment.TickCount64;

        protected virtual EResult SendToSteam(byte[] buffer, int length)
        {
            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                return SteamNetworkingSockets.SendMessageToConnection(
                    _connection,
                    pinned.AddrOfPinnedObject(),
                    (uint)length,
                    Constants.k_nSteamNetworkingSend_Reliable,
                    out _);
            }
            catch (Exception exception) when (IsNoSteam(exception))
            {
                return EResult.k_EResultInvalidState;
            }
            finally
            {
                pinned.Free();
            }
        }

        protected virtual void FlushInSteam()
        {
            try
            {
                SteamNetworkingSockets.FlushMessagesOnConnection(_connection);
            }
            catch (Exception exception) when (IsNoSteam(exception))
            {
                MarkDisconnected();
            }
        }

        protected virtual void CloseInSteam(int code, bool linger)
        {
            CloseConnection(_connection, code, "closed", linger);
        }

        // Steam may have shut down first, and its connections with it.
        internal static void CloseConnection(HSteamNetConnection connection, int code, string? debug, bool linger)
        {
            try
            {
                SteamNetworkingSockets.CloseConnection(connection, code, debug, linger);
            }
            catch (Exception exception) when (IsNoSteam(exception))
            {
            }
        }

        // The frame in _frame waits for Steam to make room.
        private void Hold(int length)
        {
            if (_backlog.Count == 0)
            {
                _movedAt = NowMs;
            }

            _backlog.Enqueue(_frame.AsSpan(0, length).ToArray());
            _backlogBytes += length;
            if (_backlogBytes > _maxBacklogBytes)
            {
                Close();
            }
        }

        private void ClearBacklog()
        {
            _backlog.Clear();
            _backlogBytes = 0;
        }

        private static SteamNetworkingConfigValue_t IntOption(ESteamNetworkingConfigValue option, int value)
        {
            var config = new SteamNetworkingConfigValue_t
            {
                m_eValue = option,
                m_eDataType = ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32,
            };
            config.m_val.m_int32 = value;
            return config;
        }
    }
}
