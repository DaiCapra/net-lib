using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artmann.Net.Server
{
    // bans.json: the addresses the server refuses. Written on every change, so a ban lasts
    // into the next start. No file until the first ban. Read at the start only: a hand edit made while the server
    // runs is lost with the next change.
    public class BanFile : INetBans
    {
        public const string FileName = "bans.json";

        private readonly string _path;
        private readonly Contents _contents;

        private BanFile(string path, Contents contents)
        {
            _path = path;
            _contents = contents;
        }

        public IReadOnlyList<string> Addresses => _contents.addresses;

        // Bans for this run only, never written.
        public static BanFile InMemory()
        {
            return new BanFile(null, new Contents());
        }

        public static BanFile Load(string folder)
        {
            var path = Path.Combine(folder, FileName);
            try
            {
                var contents = (File.Exists(path) ? JsonFiles.Read<Contents>(path) : null) ?? new Contents();
                contents.addresses ??= new List<string>();
                if (contents.addresses.Any(string.IsNullOrWhiteSpace))
                {
                    throw new FormatException("an address is null or empty");
                }

                return new BanFile(path, contents);
            }
            catch (Exception e) when (e is JsonException or FormatException)
            {
                throw new ServerConfigException($"{FileName} can't be read: {e.Message}");
            }
        }

        public bool IsBanned(string address)
        {
            return _contents.addresses.Contains(address);
        }

        public void Ban(string address)
        {
            if (!IsBanned(address))
            {
                Change(addresses => addresses.Add(address));
            }
        }

        // False when the address wasn't banned.
        public bool Unban(string address)
        {
            if (!IsBanned(address))
            {
                return false;
            }

            Change(addresses => addresses.Remove(address));
            return true;
        }

        // A failed write puts the addresses back, so memory and file agree; the error goes on.
        private void Change(Action<List<string>> change)
        {
            var before = new List<string>(_contents.addresses);
            change(_contents.addresses);
            try
            {
                if (_path != null)
                {
                    JsonFiles.Write(_path, _contents);
                }
            }
            catch (Exception)
            {
                _contents.addresses = before;
                throw;
            }
        }

        // A misspelt key must not quietly let everyone in.
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        private class Contents
        {
            public List<string> addresses = new();
        }
    }
}
