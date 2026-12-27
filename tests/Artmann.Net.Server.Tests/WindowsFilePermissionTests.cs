using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Artmann.Net.Server.Tests
{
    // Who can read the server's files on Windows.
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public class WindowsFilePermissionTests : FolderTestBase
    {
        private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

        private string KeyPath => Path.Combine(folder, ServerKeyFile.FileName);

        // As in C:\Servers.
        [SetUp]
        public void LetUsersReadTheFolder()
        {
            var info = new DirectoryInfo(folder);
            var security = info.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read,
                InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(security);
        }

        [Test]
        public void New_File_Is_For_The_Servers_User_The_System_And_Administrators()
        {
            ServerKeyFile.Load(folder);

            var security = new FileInfo(KeyPath).GetAccessControl();
            using var user = WindowsIdentity.GetCurrent();
            var allowed = new[]
            {
                user.User,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            };
            Assert.That(security.AreAccessRulesProtected, Is.True);
            Assert.That(Rules(security).Select(rule => rule.IdentityReference), Is.EquivalentTo(allowed.Distinct()));
            Assert.That(Rules(security).All(rule => rule.FileSystemRights == FileSystemRights.FullControl && !rule.IsInherited), Is.True);
        }

        [Test]
        public void Rewrite_Keeps_Rules_The_Owner_Added()
        {
            var bans = BanFile.Load(folder);
            bans.Ban("1.2.3.4");
            var info = new FileInfo(Path.Combine(folder, BanFile.FileName));
            var security = info.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read, AccessControlType.Allow));
            info.SetAccessControl(security);
            var before = Rules(security).Select(Text).ToList();

            bans.Ban("5.6.7.8");

            var after = info.GetAccessControl();
            Assert.That(after.AreAccessRulesProtected, Is.True);
            Assert.That(Rules(after).Select(Text), Is.EquivalentTo(before));
        }

        // One from an older version, or that the owner made.
        [Test]
        public void Rewrite_Keeps_Rules_From_The_Folder()
        {
            var info = new FileInfo(Path.Combine(folder, BanFile.FileName));
            File.WriteAllText(info.FullName, "{}");
            var before = Rules(info.GetAccessControl()).Select(Text).ToList();
            Assert.That(before, Is.Not.Empty);

            BanFile.Load(folder).Ban("1.2.3.4");

            var security = info.GetAccessControl();
            Assert.That(security.AreAccessRulesProtected, Is.False);
            Assert.That(Rules(security).Select(Text), Is.EquivalentTo(before));
        }

        [Test]
        public void Write_Over_A_Read_Only_File_Leaves_No_Temp_File()
        {
            var bans = BanFile.Load(folder);
            bans.Ban("1.2.3.4");
            var path = Path.Combine(folder, BanFile.FileName);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                Assert.That(() => bans.Ban("5.6.7.8"), Throws.InstanceOf<UnauthorizedAccessException>());
                Assert.That(Directory.GetFiles(folder), Is.EqualTo(new[] { path }));
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        private static string Text(FileSystemAccessRule rule)
        {
            return $"{rule.IdentityReference} {rule.AccessControlType} {rule.FileSystemRights} {rule.IsInherited}";
        }

        private static List<FileSystemAccessRule> Rules(FileSecurity security)
        {
            return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        }
    }
}
