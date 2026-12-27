using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;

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
            try
            {
                using var pipe = Connect(id, dataFolder, ConnectTimeoutMs, out var error);
                if (pipe == null)
                {
                    var folder = AdminAddress.FullPathOf(dataFolder);
                    var isDenied = IsDenied(error);
                    result = AdminResult.Refused(isDenied
                        ? $"The server on {folder} belongs to another user, or only one of the two runs as administrator. Use the server's own user."
                        : $"No server is running on {folder}.");
                    return isDenied ? Refused : NotRunning;
                }

                result = Ask(pipe, request) ?? AdminResult.Refused("The server did not answer.");
            }
            catch (ServerConfigException e)
            {
                result = AdminResult.Refused(e.Message);
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                // It went down in the middle.
                result = AdminResult.Refused($"The server did not answer: {e.Message}");
            }

            return result.ok ? Done : Refused;
        }

        // Also true for a server of another user, which only turns this one away.
        public static bool IsRunning(string id, string dataFolder)
        {
            using var pipe = Connect(id, dataFolder, 0, out var error);
            return pipe != null || IsDenied(error);
        }

        // On Linux and macOS the system itself refuses another user's socket, and that is a SocketException.
        private static bool IsDenied(Exception? error)
        {
            return error is UnauthorizedAccessException or SocketException { SocketErrorCode: SocketError.AccessDenied };
        }

        // Null when no answer came.
        private static AdminResult? Ask(NamedPipeClientStream pipe, AdminRequest request)
        {
            // Both leave the pipe open; it closes last.
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine(JsonFiles.ToLine(request));

            var read = reader.ReadLineAsync();
            var isRead = Task.WaitAny([read], AnswerTimeoutMs) == 0;
            var line = isRead ? read.GetAwaiter().GetResult() : null;
            return line == null ? null : JsonFiles.FromText<AdminResult>(line);
        }

        // Null when no server answers; the error tells why.
        private static NamedPipeClientStream? Connect(string id, string dataFolder, int timeoutMs, out Exception? error)
        {
            error = null;
            var pipe = new NamedPipeClientStream(".", AdminAddress.For(id, dataFolder), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect(timeoutMs);
                return pipe;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or SocketException)
            {
                error = e;
                pipe.Dispose();
                return null;
            }
        }
    }
}
