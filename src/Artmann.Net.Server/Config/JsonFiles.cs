using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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

        private const int FileBufferBytes = 4096;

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
            try
            {
                using (var stream = OperatingSystem.IsWindows() ? CreateOnWindows(temp) : CreateOnUnix(temp))
                {
                    if (File.Exists(path))
                    {
                        CopyPermissions(path, temp);
                    }

                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                // Still there when the swap failed, with all the secrets in it.
                File.Delete(temp);
            }
        }

        // The files hold passwords, admin keys and the server's own key: a new one is for the server's user only. One
        // that is there keeps the permissions its owner chose.
        [UnsupportedOSPlatform("windows")]
        private static FileStream CreateOnUnix(string temp)
        {
            return new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }

        // The same on Windows, where a new file would take its folder's permissions, and those often let every user of
        // the machine read. The system and the administrators keep theirs, for backups and for the owner.
        [SupportedOSPlatform("windows")]
        private static FileStream CreateOnWindows(string temp)
        {
            using var user = WindowsIdentity.GetCurrent();
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            SecurityIdentifier[] allowed =
            [
                user.User!,
                new(WellKnownSidType.LocalSystemSid, null),
                new(WellKnownSidType.BuiltinAdministratorsSid, null),
            ];
            foreach (var who in allowed)
            {
                security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, AccessControlType.Allow));
            }

            return new FileInfo(temp).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, FileBufferBytes, FileOptions.None, security);
        }

        private static void CopyPermissions(string path, string temp)
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
                return;
            }

            // The file's own rules only: those of the folder come by themselves, unless the file takes none.
            var old = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
            var security = new FileSecurity();
            security.SetAccessRuleProtection(old.AreAccessRulesProtected, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in old.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
            {
                security.AddAccessRule(rule);
            }

            new FileInfo(temp).SetAccessControl(security);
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
