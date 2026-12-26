using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Artmann.Net.Server
{
    // How the server writes its own files and its answers: every field, defaults too, enums by name.
    public static class JsonFiles
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() },
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { PutBaseFieldsFirst } },
        };

        private static readonly JsonSerializerOptions LineOptions = new(Options) { WriteIndented = false };

        public static string ToText(object value)
        {
            return JsonSerializer.Serialize(value, Options);
        }

        public static string ToLine(object value)
        {
            return JsonSerializer.Serialize(value, LineOptions);
        }

        public static T? FromText<T>(string text)
        {
            return JsonSerializer.Deserialize<T>(text, Options);
        }

        // Null for an empty file.
        public static T? Read<T>(string path) where T : class
        {
            var text = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(text) ? null : FromText<T>(text);
        }

        // Next to the old file first, then swapped in: a crash mid-write never leaves half a file.
        public static void Write(string path, object value)
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, ToText(value));
            File.Move(temp, path, overwrite: true);
        }

        // A game's config adds its fields after the ones every server has.
        private static void PutBaseFieldsFirst(JsonTypeInfo info)
        {
            foreach (var property in info.Properties)
            {
                for (var type = property.DeclaringType.BaseType; type != null; type = type.BaseType)
                {
                    property.Order++;
                }
            }
        }
    }
}
