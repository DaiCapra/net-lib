namespace Artmann.Net.Server.Tests
{
    // Each test gets an empty folder of its own.
    public abstract class FolderTestBase
    {
        protected string folder;

        [SetUp]
        public void MakeFolder()
        {
            folder = Path.Combine(Path.GetTempPath(), "net-server-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void RemoveFolder()
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
