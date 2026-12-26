using System.Runtime.InteropServices;
using Steamworks;

namespace Artmann.Net.Steam
{
    // Takes waiting messages out of Steam in batches and hands each one to its link. Reads
    // the three fields it needs at fixed offsets and copies the bytes into one reused buffer,
    // so a received message costs no garbage until the link keeps a whole one.
    public sealed class SteamMessageReader
    {
        private const int BatchSize = 64;

        private readonly IntPtr[] _batch = new IntPtr[BatchSize];
        private readonly byte[] _frame = new byte[MessageSplitter.DefaultLimit];
        private readonly int _dataOffset;
        private readonly int _sizeOffset;
        private readonly int _connectionOffset;

        public SteamMessageReader()
        {
            _dataOffset = (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_pData));
            _sizeOffset = (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_cbSize));
            _connectionOffset = (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_conn));
        }

        // Everything waiting on one connection (a client's link to its host).
        public void ReadAll(HSteamNetConnection connection, SteamLink link)
        {
            int count;
            do
            {
                count = SteamNetworkingSockets.ReceiveMessagesOnConnection(connection, _batch, BatchSize);
                for (var i = 0; i < count; i++)
                {
                    Deliver(_batch[i], link);
                }
            }
            while (count == BatchSize);
        }

        // Everything waiting in a poll group (the host), each to the link of its connection.
        public void ReadAll(HSteamNetPollGroup pollGroup, Dictionary<uint, SteamLink> links)
        {
            int count;
            do
            {
                count = SteamNetworkingSockets.ReceiveMessagesOnPollGroup(pollGroup, _batch, BatchSize);
                for (var i = 0; i < count; i++)
                {
                    var connection = (uint)Marshal.ReadInt32(_batch[i], _connectionOffset);
                    links.TryGetValue(connection, out var link);
                    Deliver(_batch[i], link);
                }
            }
            while (count == BatchSize);
        }

        // Always gives the message back to Steam. A frame longer than ours can't be one of ours.
        private void Deliver(IntPtr message, SteamLink? link)
        {
            if (link != null)
            {
                var size = Marshal.ReadInt32(message, _sizeOffset);
                if (size > _frame.Length)
                {
                    link.Close();
                }
                else
                {
                    Marshal.Copy(Marshal.ReadIntPtr(message, _dataOffset), _frame, 0, size);
                    link.OnFrame(_frame, size);
                }
            }

            SteamNetworkingMessage_t.Release(message);
        }
    }
}
