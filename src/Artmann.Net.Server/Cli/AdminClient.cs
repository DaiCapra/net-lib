using System.IO.Pipes;

namespace Artmann.Net.Server
{
    // The CLI's end: sends one command to the server of a data folder and waits for the answer.
    public static class AdminClient
    {
        public const int Done = 0;
        public const int Refused = 1;
        public const int NotRunning = 2;

        private const int ConnectTimeoutMs = 2000;

        // A save of a big world takes seconds; the shutdown save too.
        private const int AnswerTimeoutMs = 120000;

        public static int Send(string id, string dataFolder, AdminRequest request, out AdminResult result)
        {
            using var pipe = new NamedPipeClientStream(".", AdminAddress.For(id, dataFolder), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect(ConnectTimeoutMs);
            }
            catch (Exception e) when (e is TimeoutException || e is IOException || e is UnauthorizedAccessException)
            {
                result = AdminResult.Refused($"No server is running on {Path.GetFullPath(dataFolder)}.");
                return NotRunning;
            }

            // Both leave the pipe open; it closes last.
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine(JsonFiles.ToLine(request));

            var read = reader.ReadLineAsync();
            if (!read.Wait(AnswerTimeoutMs) || read.Result == null)
            {
                result = AdminResult.Refused("The server did not answer.");
                return Refused;
            }

            result = JsonFiles.FromText<AdminResult>(read.Result);
            return result.ok ? Done : Refused;
        }

        public static bool IsRunning(string id, string dataFolder)
        {
            using var pipe = new NamedPipeClientStream(".", AdminAddress.For(id, dataFolder), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect(0);
                return true;
            }
            catch (Exception e) when (e is TimeoutException || e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
