using System.Text.Json;

namespace Artmann.Net.Server
{
    // bans.json: the addresses the server refuses. Written on every change, so a ban lasts
    // into the next start. No file until the first ban.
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
            if (!File.Exists(path))
            {
                return new BanFile(path, new Contents());
            }

            try
            {
                var contents = JsonFiles.Read<Contents>(path);
                contents ??= new Contents();
                contents.addresses ??= new List<string>();
                return new BanFile(path, contents);
            }
            catch (JsonException e)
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
            if (IsBanned(address))
            {
                return;
            }

            _contents.addresses.Add(address);
            try
            {
                Save();
            }
            catch (Exception)
            {
                _contents.addresses.Remove(address);
                throw;
            }
        }

        // False when the address wasn't banned.
        public bool Unban(string address)
        {
            var index = _contents.addresses.IndexOf(address);
            if (index < 0)
            {
                return false;
            }

            _contents.addresses.RemoveAt(index);
            try
            {
                Save();
            }
            catch (Exception)
            {
                _contents.addresses.Insert(index, address);
                throw;
            }

            return true;
        }

        private void Save()
        {
            if (_path != null)
            {
                JsonFiles.Write(_path, _contents);
            }
        }

        private class Contents
        {
            public List<string> addresses = new();
        }
    }
}
