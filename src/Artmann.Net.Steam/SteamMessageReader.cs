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

        // Instead of a count, when Steam isn't running.
        private const int NoSteam = -1;

        private readonly IntPtr[] _batch = new IntPtr[BatchSize];
        private readonly byte[] _frame = new byte[MessageSplitter.DefaultLimit];
        private readonly int _dataOffset = OffsetOf(nameof(SteamNetworkingMessage_t.m_pData));
        private readonly int _sizeOffset = OffsetOf(nameof(SteamNetworkingMessage_t.m_cbSize));
        private readonly int _connectionOffset = OffsetOf(nameof(SteamNetworkingMessage_t.m_conn));

        // Everything waiting on one connection (a client's link to its host). Steam may have shut down, and the
        // connections with it: the links are disconnected then, here and below.
        public void ReadAll(HSteamNetConnection connection, SteamLink link)
        {
            int count;
            do
            {
                count = Receive(connection);
                if (count == NoSteam)
                {
                    link.MarkDisconnected();
                }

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
                count = Receive(pollGroup);
                if (count == NoSteam)
                {
                    foreach (var lost in links.Values)
                    {
                        lost.MarkDisconnected();
                    }
                }

                for (var i = 0; i < count; i++)
                {
                    var connection = (uint)Marshal.ReadInt32(_batch[i], _connectionOffset);
                    links.TryGetValue(connection, out var link);
                    Deliver(_batch[i], link);
                }
            }
            while (count == BatchSize);
        }

        // Only Steam's call is guarded: an error from the link is not Steam's.
        private int Receive(HSteamNetConnection connection)
        {
            try
            {
                return Math.Max(0, SteamNetworkingSockets.ReceiveMessagesOnConnection(connection, _batch, BatchSize));
            }
            catch (Exception exception) when (SteamLink.IsNoSteam(exception))
            {
                return NoSteam;
            }
        }

        private int Receive(HSteamNetPollGroup pollGroup)
        {
            try
            {
                return Math.Max(0, SteamNetworkingSockets.ReceiveMessagesOnPollGroup(pollGroup, _batch, BatchSize));
            }
            catch (Exception exception) when (SteamLink.IsNoSteam(exception))
            {
                return NoSteam;
            }
        }

        // Always gives the message back to Steam.
        private void Deliver(IntPtr message, SteamLink? link)
        {
            try
            {
                if (link != null)
                {
                    HandOver(message, link);
                }
            }
            finally
            {
                SteamNetworkingMessage_t.Release(message);
            }
        }

        // An empty frame, or one longer than ours, can't be one of ours. An empty one has no data to copy from.
        private void HandOver(IntPtr message, SteamLink link)
        {
            var size = Marshal.ReadInt32(message, _sizeOffset);
            if (size <= 0 || size > _frame.Length)
            {
                link.Close();
                return;
            }

            Marshal.Copy(Marshal.ReadIntPtr(message, _dataOffset), _frame, 0, size);
            link.OnFrame(_frame, size);
        }

        private static int OffsetOf(string field)
        {
            return (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(field);
        }
    }
}
