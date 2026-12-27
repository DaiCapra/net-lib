using System.Text;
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

        public static void Write(string path, object value)
        {
            WriteText(path, ToText(value));
        }

        // Next to the old file first, then swapped in: a crash mid-write never leaves half a file. On the disk before
        // the swap, or a power cut could leave an empty one.
        public static void WriteText(string path, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var temp = path + ".tmp";
            File.Delete(temp);
            using (var stream = new FileStream(temp, NewFileOptions()))
            {
                if (!OperatingSystem.IsWindows() && File.Exists(path))
                {
                    File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
                }

                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }

        // The files hold passwords, admin keys and the server's own key: a new one is for the server's user only.
        private static FileStreamOptions NewFileOptions()
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            return options;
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
