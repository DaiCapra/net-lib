using System.Diagnostics;

namespace Artmann.Net.Server
{
    // One server per data folder: held from before the world loads until the server is done with its files. The
    // system lets go of it however the process ends.
    public static class DataFolderLock
    {
        // Stays in the folder. Deleting it would let two servers each lock a file of their own.
        public const string FileName = "server.lock";

        // 'stop' is answered a moment before the process lets go, and the next server may be started right then.
        private const int WaitMs = 3000;
        private const int RetryMs = 50;

        // Throws ServerConfigException when another server has it.
        public static IDisposable Take(string folder)
        {
            var path = Path.Combine(folder, FileName);
            var waited = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (waited.ElapsedMilliseconds < WaitMs)
                {
                    Thread.Sleep(RetryMs);
                }
                catch (IOException e)
                {
                    throw new ServerConfigException($"A server already runs on {folder}. ({e.Message})");
                }
                catch (UnauthorizedAccessException e)
                {
                    throw new ServerConfigException($"{FileName} can't be opened: {e.Message}");
                }
            }
        }
    }
}
