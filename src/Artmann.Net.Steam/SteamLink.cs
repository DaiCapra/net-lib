using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Steamworks;

namespace Artmann.Net.Steam
{
    // One Steam connection as an ITransport. Messages over Steam's size limit go out in
    // several frames (MessageSplitter) and are put back together on the way in. The address
    // is the other player's Steam ID, so bans and cooldowns follow the account.
    // Steam takes only so much unsent data per connection; what doesn't fit waits in a
    // backlog that Flush hands over as Steam sends.
    public class SteamLink : ITransport
    {
        // A NetDisconnectReason travels as Steam's end reason, counted from here.
        private const int CloseReasonBase = (int)ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_App_Min;

        // Give snapshots more room in Steam's send queue. The backlog handles overflow.
        private const int SendBufferBytes = 16 * 1024 * 1024;

        // A player whose backlog grows past this has stopped reading; the link closes.
        private const int MaxBacklogBytes = 64 * 1024 * 1024;

        private readonly HSteamNetConnection _connection;
        private readonly MessageSplitter _splitter;
        private readonly Queue<byte[]> _inbox = new();

        // Frames Steam had no room for yet, in order. Later frames wait behind them.
        private readonly Queue<byte[]> _backlog = new();
        private long _backlogBytes;

        // One outgoing frame at a time; Steam copies it when sending.
        private readonly byte[] _frame;
        private bool _closed;

        // maxReceiveBytes: the largest message the other side may send this one
        // (NetLimits.maxClientMessageBytes on the host, maxHostMessageBytes on a client).
        public SteamLink(HSteamNetConnection connection, ulong steamId, int maxReceiveBytes)
        {
            _connection = connection;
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
                var status = new SteamNetConnectionRealTimeStatus_t();
                var lane = new SteamNetConnectionRealTimeLaneStatus_t();
                var isRead = SteamNetworkingSockets.GetConnectionRealTimeStatus(_connection, ref status, 0, ref lane) == EResult.k_EResultOK;
                return isRead ? status.m_nPing : 0;
            }
        }

        // The options for a listen socket or a connection: its links get these too.
        public static SteamNetworkingConfigValue_t[] Options()
        {
            return new[]
            {
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize, SendBufferBytes),
                // Zero leaves Steam's bandwidth estimation without an application rate clamp.
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, 0),
                IntOption(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, 0),
            };
        }

        public void Send(byte[] message)
        {
            var count = _splitter.FrameCount(message.Length);
            for (var i = 0; i < count && !_closed; i++)
            {
                var length = _splitter.WriteFrame(message, i, _frame);
                var isSent = _backlog.Count == 0 && TrySend(_frame, length);
                if (!isSent && !_closed)
                {
                    Hold(length);
                }
            }
        }

        // Hands waiting frames to Steam as it makes room. Call every frame.
        public void Flush()
        {
            while (!_closed && _backlog.TryPeek(out var frame) && TrySend(frame, frame.Length))
            {
                _backlogBytes -= _backlog.Dequeue().Length;
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            return _inbox.TryDequeue(out message);
        }

        // Lets what is still being sent go out first, so a refusal reaches the player.
        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;

            // What still waits goes to Steam before the linger, so a refusal still arrives.
            while (_backlog.TryPeek(out var frame) && SendToSteam(frame, frame.Length) == EResult.k_EResultOK)
            {
                BytesSent += _backlog.Dequeue().Length;
            }

            ClearBacklog();
            var code = reason == NetDisconnectReason.Unknown ? 0 : CloseReasonBase + (int)reason;
            SteamNetworkingSockets.CloseConnection(_connection, code, "closed", true);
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
        // Anything that isn't ours closes the link.
        public void OnFrame(byte[] frame, int length)
        {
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
                return true;
            }

            if (result != EResult.k_EResultLimitExceeded)
            {
                Close();
            }

            return false;
        }

        private EResult SendToSteam(byte[] buffer, int length)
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
            finally
            {
                pinned.Free();
            }
        }

        // The frame in _frame waits for Steam to make room.
        private void Hold(int length)
        {
            _backlog.Enqueue(_frame.AsSpan(0, length).ToArray());
            _backlogBytes += length;
            if (_backlogBytes > MaxBacklogBytes)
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
