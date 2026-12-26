using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artmann.Net.Server
{
    // admins.json: players promoted to admin, each with the key their game keeps for this
    // server. A key logs its player in on every join. Written on every change; no file until
    // the first promotion. Read at the start only: a hand edit made while the server runs is
    // lost with the next change.
    public class AdminFile
    {
        public const string FileName = "admins.json";

        private static readonly int KeyLength = new PasswordProof().NewAdminKey().Length;

        private readonly string _path;
        private readonly Contents _contents;
        private readonly List<byte[]> _keys = new();

        private AdminFile(string path, Contents contents)
        {
            _path = path;
            _contents = contents;
            RebuildKeys();
        }

        public IReadOnlyList<AdminEntry> Admins => _contents.admins;

        public IReadOnlyList<byte[]> Keys => _keys;

        // Admins for this run only, never written.
        public static AdminFile InMemory()
        {
            return new AdminFile(null, new Contents());
        }

        public static AdminFile Load(string folder)
        {
            var path = Path.Combine(folder, FileName);
            try
            {
                var contents = (File.Exists(path) ? JsonFiles.Read<Contents>(path) : null) ?? new Contents();
                contents.admins ??= new List<AdminEntry>();
                contents.admins.ForEach(Check);
                return new AdminFile(path, contents);
            }
            catch (Exception e) when (e is JsonException or FormatException)
            {
                throw new ServerConfigException($"{FileName} can't be read: {e.Message}");
            }
        }

        private static void Check(AdminEntry entry)
        {
            if (string.IsNullOrWhiteSpace(entry?.name) || entry.key == null)
            {
                throw new FormatException("an admin entry must be { \"name\": ..., \"key\": ... }");
            }

            // Anyone could log in with an empty key, and guess a short one.
            if (Convert.FromBase64String(entry.key).Length != KeyLength)
            {
                throw new FormatException($"the key of '{entry.name}' is not one the server made. Remove the entry and promote the player again.");
            }
        }

        // Entries are told apart by key: names aren't unique, so another player with the same
        // name keeps their entry.
        public void Add(string name, byte[] key)
        {
            Replace(key, name, key);
        }

        // Takes the old key's entry out and adds the new one in one write, so a failed write keeps the old one.
        public void Replace(byte[] oldKey, string name, byte[] key)
        {
            var oldText = Convert.ToBase64String(oldKey);
            var before = new List<AdminEntry>(_contents.admins);
            _contents.admins.RemoveAll(entry => entry.key == oldText);
            _contents.admins.Add(new AdminEntry { name = name, key = Convert.ToBase64String(key) });
            Changed(before);
        }

        // The keys of every entry with that name.
        public List<byte[]> KeysOf(string name)
        {
            return _contents.admins
                .Where(entry => string.Equals(entry.name, name, StringComparison.OrdinalIgnoreCase))
                .Select(entry => Convert.FromBase64String(entry.key))
                .ToList();
        }

        // The entries with those keys, in one write. False when there is none.
        public bool RemoveKeys(IReadOnlyList<byte[]> keys)
        {
            var texts = keys.Select(key => Convert.ToBase64String(key)).ToList();
            var before = new List<AdminEntry>(_contents.admins);
            if (_contents.admins.RemoveAll(entry => texts.Contains(entry.key)) == 0)
            {
                return false;
            }

            Changed(before);
            return true;
        }

        // A failed write puts the entries back, so memory and file agree; the error goes on.
        private void Changed(List<AdminEntry> before)
        {
            try
            {
                if (_path != null)
                {
                    JsonFiles.Write(_path, _contents);
                }
            }
            catch (Exception)
            {
                _contents.admins = before;
                throw;
            }
            finally
            {
                RebuildKeys();
            }
        }

        private void RebuildKeys()
        {
            _keys.Clear();
            foreach (var entry in _contents.admins)
            {
                _keys.Add(Convert.FromBase64String(entry.key));
            }
        }

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        private class Contents
        {
            public List<AdminEntry> admins = new();
        }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class AdminEntry
    {
        // The player's name when promoted, for the owner to read and for demote.
        public string name;

        // Base64. Whoever has it is admin on this server.
        public string key;
    }
}
