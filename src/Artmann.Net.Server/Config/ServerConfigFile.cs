using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Artmann.Net.Server
{
    public class ServerConfigResult<T>
    {
        public T config;

        // The file did not exist and was written with the defaults.
        public bool isNew;

        // Keys missing from the file that took their default, like "world.seed".
        public List<string> defaulted = new();
    }

    // Reads server.json, writing it with the defaults when it is missing. Otherwise only a
    // setting an admin changes (SaveKey) rewrites it.
    public static class ServerConfigFile
    {
        public const string FileName = "server.json";

        private static readonly JsonDocumentOptions ParseOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        private static readonly JsonReaderOptions ReaderOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        public static ServerConfigResult<T> Load<T>(string folder) where T : ServerConfig, new()
        {
            var path = Path.Combine(folder, FileName);
            if (!File.Exists(path))
            {
                var defaults = new T();
                Save(folder, defaults);
                return new ServerConfigResult<T> { config = defaults, isNew = true };
            }

            var result = new ServerConfigResult<T>();
            var text = File.ReadAllText(path);
            Parse(text);
            CheckKeys(text, ToJson(new T()), typeof(T), result.defaulted);
            result.config = Read<T>(text);
            result.config.Check();
            return result;
        }

        public static void Save(string folder, ServerConfig config)
        {
            JsonFiles.Write(Path.Combine(folder, FileName), config);
        }

        // Changes only that key in the file as it is now, so hand edits made while the
        // server runs stay (their comments don't). The file is written whole from the config when it is gone. A
        // section is saved whole, by its own key.
        public static void SaveKey(string folder, ServerConfig config, string key)
        {
            // Any other key would be written too, and stop the next start as unknown.
            var values = ToJson(config);
            if (values.All(property => property.Key != key))
            {
                throw new ArgumentException($"{FileName} has no key '{key}' at its top.", nameof(key));
            }

            var path = Path.Combine(folder, FileName);
            if (!File.Exists(path))
            {
                Save(folder, config);
                return;
            }

            var file = Parse(File.ReadAllText(path));
            file[key] = values[key]?.DeepClone();
            JsonFiles.Write(path, file);
        }

        private static JsonObject ToJson(ServerConfig config)
        {
            return JsonSerializer.SerializeToNode(config, config.GetType(), JsonFiles.Options)!.AsObject();
        }

        // A key that is there twice counts with its last value, here and in Read.
        private static JsonObject Parse(string text)
        {
            try
            {
                using var document = JsonDocument.Parse(text, ParseOptions);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ServerConfigException($"{FileName} is not valid JSON, at line 1: it must be an object {{ }}.");
                }

                var file = new JsonObject();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    file[property.Name] = JsonSerializer.SerializeToNode(property.Value);
                }

                return file;
            }
            catch (JsonException e)
            {
                throw new ServerConfigException($"{FileName} is not valid JSON, at line {e.LineNumber + 1}: {TextOf(e)}");
            }
        }

        // Unknown keys stop the start; missing ones are listed and take their default.
        private static void CheckKeys(string text, JsonObject known, Type type, List<string> defaulted)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var reader = new Utf8JsonReader(bytes, ReaderOptions);
            reader.Read();
            CheckKeys(ref reader, bytes, known, type, "", defaulted);
        }

        // The reader is at the section's start, and at its end afterwards.
        private static void CheckKeys(ref Utf8JsonReader reader, byte[] bytes, JsonObject known, Type type, string section, List<string> defaulted)
        {
            var properties = JsonFiles.Options.GetTypeInfo(type).Properties;

            // Upper and lower case count, unlike in the object's own lookup.
            var names = known.Select(property => property.Key).ToList();
            var found = new HashSet<string>();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var key = reader.GetString()!;
                if (!names.Contains(key))
                {
                    var line = 1 + bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n');
                    throw new ServerConfigException($"{FileName} has an unknown key '{section}{key}' at line {line}.");
                }

                found.Add(key);
                reader.Read();
                var keyType = properties.First(property => property.Name == key).PropertyType;

                // A dictionary's keys are the owner's own.
                var isSection = JsonFiles.Options.GetTypeInfo(keyType).Kind == JsonTypeInfoKind.Object;
                if (isSection && known[key] is JsonObject knownSection && reader.TokenType == JsonTokenType.StartObject)
                {
                    CheckKeys(ref reader, bytes, knownSection, keyType, $"{section}{key}.", defaulted);
                }
                else
                {
                    reader.Skip();
                }
            }

            defaulted.AddRange(names.Where(name => !found.Contains(name)).Select(name => section + name));
        }

        private static T Read<T>(string text) where T : ServerConfig
        {
            try
            {
                return JsonFiles.FromText<T>(text)!;
            }
            catch (JsonException e)
            {
                throw new ServerConfigException($"{FileName} has a wrong value: {TextOf(e)} Path '{e.Path?.TrimStart('$', '.')}'.");
            }
        }

        // Without the place at the message's end: its lines count from 0.
        private static string TextOf(JsonException e)
        {
            var end = e.Message.IndexOf(e.Path != null ? " Path: " : " LineNumber: ", StringComparison.Ordinal);
            return end < 0 ? e.Message : e.Message.Substring(0, end);
        }
    }
}
