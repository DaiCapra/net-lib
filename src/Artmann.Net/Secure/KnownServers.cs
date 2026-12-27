using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Artmann.Net
{
    // A client's list of the servers it has met: each one's public key (SecureTransport.ServerKey), under the
    // address the game connects to. Two spellings of one address are the same server: capitals, spaces around it,
    // a dot at the host's end, another way to write an IP address. Kept in one JSON file, which several games
    // running at once can share: each change is made to what the file holds by then. An empty file next to it
    // (.lock) lets them take turns.
    public class KnownServers
    {
        // Another game, or a virus scanner, can have the file open for a moment.
        private const int MaxTries = 10;
        private const int RetryMs = 20;

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        private readonly string _path;
        private Dictionary<string, byte[]> _keys;

        // Without a file, no servers are known. Throws IOException or UnauthorizedAccessException when there is one
        // that can't be read now: to go on without it would take any server's key again.
        public KnownServers(string path)
        {
            _path = path;
            if (!TryRead(out _keys))
            {
                using var turn = WaitForTurn();
                _keys = ReadOrMoveAside();
            }

            _keys ??= new();
        }

        // Some or all of what the file held was no list of keys, so servers met before can count as new: the game
        // should say so. A file with nothing to read in it is kept under its name and .bad.
        public bool WasDamaged { get; private set; }

        // Null for a server not met yet. What another game running now has met shows after the next change here.
        public byte[]? KeyOf(string address)
        {
            return _keys.GetValueOrDefault(NameOf(address));
        }

        // Throws ArgumentException for bytes that are no server's public key, and IOException or
        // UnauthorizedAccessException when the file can't be read or written: nothing is changed then.
        public void Remember(string address, byte[] key)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (!P256.IsPublicKey(key))
            {
                throw new ArgumentException("Not a server's public key.", nameof(key));
            }

            var name = NameOf(address);
            Change(keys =>
            {
                keys[name] = (byte[])key.Clone();
                return true;
            });
        }

        // Throws as Remember does when the file can't be read or written.
        public void Forget(string address)
        {
            var name = NameOf(address);
            Change(keys => keys.Remove(name));
        }

        // change: false when there was nothing to change.
        private void Change(Func<Dictionary<string, byte[]>, bool> change)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)));
            using var turn = WaitForTurn();

            // A file deleted or damaged since is written again from what this game knows.
            var keys = ReadOrMoveAside() ?? new(_keys);
            if (change(keys))
            {
                Write(keys);
            }

            _keys = keys;
        }

        // The lock file stays: deleting it could let two in at once.
        private FileStream WaitForTurn()
        {
            return Retry(() => new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }

        // Null when there is no file, or no longer.
        private Dictionary<string, byte[]> ReadOrMoveAside()
        {
            if (!TryRead(out var keys))
            {
                WasDamaged = true;
                Retry(() => File.Move(_path, _path + ".bad", overwrite: true));
            }

            return keys;
        }

        // False when the file is no list of keys. Null keys when there is no file.
        private bool TryRead(out Dictionary<string, byte[]> keys)
        {
            keys = null;
            Dictionary<string, byte[]> read;
            try
            {
                read = JsonSerializer.Deserialize<Dictionary<string, byte[]>>(Retry(() => File.ReadAllText(_path)));
            }
            catch (Exception e) when (IsMissing(e))
            {
                return true;
            }
            catch (JsonException)
            {
                return false;
            }

            if (read == null)
            {
                return false;
            }

            keys = new();
            foreach (var (address, key) in read)
            {
                if (P256.IsPublicKey(key))
                {
                    keys[NameOf(address)] = key;
                }
                else
                {
                    WasDamaged = true;
                }
            }

            return true;
        }

        // Next to it first, and on the disk before the swap: a crash half way leaves the old file, not an empty one.
        private void Write(Dictionary<string, byte[]> keys)
        {
            var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = File.Create(temp))
                {
                    JsonSerializer.Serialize(stream, keys, Options);
                    stream.Flush(flushToDisk: true);
                }

                Retry(() => File.Move(temp, _path, overwrite: true));
            }
            finally
            {
                File.Delete(temp);
            }
        }

        // One spelling for each address. What is no host and port stays as it is, in small letters.
        private static string NameOf(string address)
        {
            var text = address.Trim().ToLowerInvariant();
            var colon = text.LastIndexOf(':');

            // An IPv6 address without brackets is all colons, and has no port.
            var isBare = !text.StartsWith('[') && text.IndexOf(':') != colon;
            var hasPort = !isBare && colon > text.LastIndexOf(']');
            var host = (hasPort ? text[..colon] : text).Trim();
            var port = hasPort ? text[(colon + 1)..].Trim() : "";
            if (host.StartsWith('[') && host.EndsWith(']'))
            {
                host = host[1..^1];
            }

            if (host.EndsWith('.'))
            {
                host = host[..^1];
            }

            // A number alone would pass for an IP address too.
            if (host.AsSpan().ContainsAny('.', ':') && IPAddress.TryParse(host, out var ip))
            {
                ip = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
                host = ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
            }

            if (ushort.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                port = number.ToString(CultureInfo.InvariantCulture);
            }

            return hasPort ? $"{host}:{port}" : host;
        }

        private static void Retry(Action action)
        {
            Retry(() =>
            {
                action();
                return true;
            });
        }

        private static T Retry<T>(Func<T> action)
        {
            for (var tries = 1; ; tries++)
            {
                try
                {
                    return action();
                }
                catch (Exception e) when (tries < MaxTries && e is IOException or UnauthorizedAccessException && !IsMissing(e))
                {
                    Thread.Sleep(RetryMs);
                }
            }
        }

        private static bool IsMissing(Exception e)
        {
            return e is FileNotFoundException or DirectoryNotFoundException;
        }
    }
}
