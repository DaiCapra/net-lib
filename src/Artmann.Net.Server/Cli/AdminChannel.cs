using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Artmann.Net.Server
{
    // The running server's end of the CLI. Only this user can connect. There is no network port,
    // but Windows shares its pipes: someone signed in as this same user on another machine can
    // open it from there where file sharing (SMB) lets them in. It can't be closed to the NETWORK
    // group instead: an owner who works over SSH or PowerShell remoting is in that too.
    // Each connection is one request and one answer.
    // Requests run on the main thread, in a frame. A command that goes on after its answer (a
    // save) answers once it ended, 'stop' once the world is saved and the server is down.
    public class AdminChannel : IDisposable
    {
        private const int MaxRequestChars = 4096;
        private const int ReadBufferChars = 1024;

        // The CLI sends its request as soon as it is connected.
        private const int RequestTimeoutMs = 10000;

        // After a failure to listen, how long until the next try. Doubles up to the most.
        private const int FirstRetryMs = 500;
        private const int MaxRetryMs = 60000;

        // Close waits this long for the last answers to be written.
        private const int LastAnswersMs = 1000;

        private readonly ServerAdmin _admin;
        private readonly MainThread _mainThread;
        private readonly ILogger _logger;

        private readonly object _lock = new();

        // An answer is the line of JSON that is sent. It is made on the main thread: its data may be the game's own
        // list, which the next frame changes.
        private readonly List<TaskCompletionSource<string>> _stopWaiters = new();

        // Requests posted to the main thread that it hasn't picked up yet, with their command. Once the loop has
        // stopped nobody pumps it, so Close answers these rather than leave the CLI waiting.
        private readonly Dictionary<TaskCompletionSource<string>, string> _pending = new();

        // Commands the main thread started that have no answer yet. The end of one may need a frame too, so Close
        // answers these as well.
        private readonly HashSet<TaskCompletionSource<string>> _started = new();

        // Connections being served, and some that are done.
        private readonly List<Task> _serving = new();

        // Set by the first Close: how the server ended, for any 'stop' that comes after.
        private AdminResult _closed;
        private CancellationTokenSource _cancel;
        private string _address;

        public AdminChannel(ServerAdmin admin, MainThread mainThread, ILogger logger)
        {
            _admin = admin;
            _mainThread = mainThread;
            _logger = logger;
        }

        // Throws ServerConfigException when another server is open on the folder.
        public void Open(string id, string dataFolder)
        {
            // Before the address is set: Close must not delete the other one's socket.
            if (AdminClient.IsRunning(id, dataFolder))
            {
                throw new ServerConfigException($"A server already runs on {AdminAddress.FullPathOf(dataFolder)}.");
            }

            _address = AdminAddress.For(id, dataFolder);
            TryDeleteStaleSocket();
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            _ = Task.Run(() => AcceptLoop(token));
        }

        // After the shutdown save, or a crash: answers every 'stop' that waited for it, every
        // command that hasn't ended, and every request the main thread will now never run.
        // Only the first call counts.
        public void Close(AdminResult result)
        {
            Task[] serving;
            lock (_lock)
            {
                if (_closed != null)
                {
                    return;
                }

                _closed = result;
                var stopAnswer = LineOf(result);
                foreach (var waiter in _stopWaiters)
                {
                    waiter.TrySetResult(stopAnswer);
                }

                _stopWaiters.Clear();

                var pendingAnswer = LineOf(AdminResult.Refused("The server stopped before it could answer."));
                foreach (var (waiter, command) in _pending)
                {
                    waiter.TrySetResult(command == AdminCommands.Stop ? stopAnswer : pendingAnswer);
                }

                _pending.Clear();

                var startedAnswer = LineOf(AdminResult.Refused("The server stopped before the command finished."));
                foreach (var waiter in _started)
                {
                    waiter.TrySetResult(startedAnswer);
                }

                _started.Clear();
                serving = _serving.ToArray();
            }

            _cancel?.Cancel();
            TryDeleteStaleSocket();

            // The process may end right after this, and an answer not written yet with it.
            Task.WaitAny([Task.WhenAll(serving)], LastAnswersMs);
        }

        public void Dispose()
        {
            _cancel?.Cancel();
            _cancel?.Dispose();
        }

        // Some folders (network shares, Docker mounts) can't hold a socket, so a failure may last as long as the server
        // runs: it is logged once, not on every try.
        private async Task AcceptLoop(CancellationToken token)
        {
            string failure = null;
            var isUnreachable = false;
            var retryMs = FirstRetryMs;
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(_address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    if (isUnreachable)
                    {
                        isUnreachable = false;
                        failure = null;
                        _logger.Log(LogLevel.Info, "Commands from the command line can reach this server again.");
                    }

                    await pipe.WaitForConnectionAsync(token);
                    failure = null;
                    retryMs = FirstRetryMs;
                    var connection = pipe;
                    pipe = null;
                    lock (_lock)
                    {
                        _serving.RemoveAll(task => task.IsCompleted);
                        _serving.Add(Task.Run(() => Serve(connection, token), CancellationToken.None));
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    if (e.Message != failure)
                    {
                        failure = e.Message;
                        _logger.Log(LogLevel.Warn, $"The admin channel could not accept: {e.Message}");
                    }

                    // No pipe at all, rather than one client that failed.
                    if (pipe == null && !isUnreachable)
                    {
                        isUnreachable = true;
                        _logger.Log(LogLevel.Warn, "Commands from the command line can't reach this server until that works.");
                    }

                    // Before the wait: a client could still connect to it, and get no answer.
                    pipe?.Dispose();
                    await Task.Delay(retryMs, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    retryMs = Math.Min(retryMs * 2, MaxRetryMs);
                }
                finally
                {
                    pipe?.Dispose();
                }
            }
        }

        private async Task Serve(NamedPipeServerStream pipe, CancellationToken token)
        {
            await using (pipe)
            {
                try
                {
                    using var reader = new StreamReader(pipe, leaveOpen: true);
                    await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                    var answer = await Answer(await ReadRequest(reader, token));
                    await writer.WriteLineAsync(answer);
                }
                catch (IOException)
                {
                    // The CLI went away before the answer.
                }
                catch (OperationCanceledException)
                {
                    // No request came in time, or the server stopped first.
                }
            }
        }

        // Up to the line's end. Of a line that is too long only the start is kept, enough for Parse to refuse it: the
        // rest is still read, or the CLI would wait to send it and never read the answer.
        private static async Task<string> ReadRequest(StreamReader reader, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(RequestTimeoutMs);
            var line = new StringBuilder();
            var buffer = new char[ReadBufferChars];
            while (true)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(), timeout.Token);
                var end = Array.IndexOf(buffer, '\n', 0, count);
                if (line.Length <= MaxRequestChars)
                {
                    line.Append(buffer, 0, end < 0 ? count : end);
                }

                if (count == 0 || end >= 0)
                {
                    return line.ToString();
                }
            }
        }

        // The data is the game's own, and may be something JSON can't hold.
        private string LineOf(AdminResult result)
        {
            try
            {
                return JsonFiles.ToLine(result);
            }
            catch (Exception e)
            {
                _logger.Log(LogLevel.Error, $"The answer '{result.message}' could not be sent: {e}");
                return JsonFiles.ToLine(AdminResult.Refused($"The command ran, but its answer could not be sent: {e.Message}"));
            }
        }

        private async Task<string> Answer(string line)
        {
            var request = Parse(line);
            if (request?.command == null)
            {
                return LineOf(AdminResult.Refused("The request was not understood."));
            }

            var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (_closed != null)
                {
                    return LineOf(request.command == AdminCommands.Stop ? _closed : AdminResult.Refused("The server has stopped."));
                }

                _pending.Add(answer, request.command);
            }

            _mainThread.Post(_ => Start(request, answer), null);
            return await answer.Task;
        }

        // On the main thread.
        private void Start(AdminRequest request, TaskCompletionSource<string> answer)
        {
            var isStop = request.command == AdminCommands.Stop;
            lock (_lock)
            {
                // Close already answered it.
                if (!_pending.Remove(answer))
                {
                    return;
                }

                if (isStop)
                {
                    _stopWaiters.Add(answer);
                }
                else
                {
                    _started.Add(answer);
                }
            }

            var result = _admin.Execute(request.command, request.argument);
            if (isStop)
            {
                return;
            }

            if (result.end == null)
            {
                Finish(answer, result);
            }
            else
            {
                _ = AnswerAtTheEnd(result.end, answer);
            }
        }

        // The await comes back to the main thread, which is installed while the server runs.
        private async Task AnswerAtTheEnd(Task<AdminResult> end, TaskCompletionSource<string> answer)
        {
            Finish(answer, await end);
        }

        // On the main thread. Does nothing when Close was first: a command gets one answer.
        private void Finish(TaskCompletionSource<string> answer, AdminResult result)
        {
            var line = LineOf(result);
            lock (_lock)
            {
                if (_started.Remove(answer))
                {
                    answer.TrySetResult(line);
                }
            }
        }

        private static AdminRequest Parse(string line)
        {
            if (line.Length > MaxRequestChars)
            {
                return null;
            }

            try
            {
                return JsonFiles.FromText<AdminRequest>(line);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // A socket file left by a server that was killed would stop the next one listening. ServerProgram holds the
        // folder's lock by now, so it is no other server's.
        private void TryDeleteStaleSocket()
        {
            if (!OperatingSystem.IsWindows() && _address != null && File.Exists(_address))
            {
                File.Delete(_address);
            }
        }
    }
}
