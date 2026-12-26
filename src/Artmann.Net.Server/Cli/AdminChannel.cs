using System.IO.Pipes;
using System.Text.Json;

namespace Artmann.Net.Server
{
    // The running server's end of the CLI. Only this user can connect, and only from this
    // machine: there is no network port. Each connection is one request and one answer.
    // Requests run on the main thread, in a frame. A command that goes on after its answer (a
    // save) answers once it ended, 'stop' once the world is saved and the server is down.
    public class AdminChannel : IDisposable
    {
        private const int MaxRequestChars = 4096;

        private readonly ServerAdmin _admin;
        private readonly MainThread _mainThread;
        private readonly ILogger _logger;

        private readonly object _lock = new();
        private readonly List<TaskCompletionSource<AdminResult>> _stopWaiters = new();

        // Requests posted to the main thread that it hasn't picked up yet. Once the loop has
        // stopped nobody pumps it, so Close answers these rather than leave the CLI waiting.
        private readonly HashSet<TaskCompletionSource<AdminResult>> _pending = new();

        // Commands the main thread started that have no answer yet. The end of one may need a frame too, so Close
        // answers these as well.
        private readonly HashSet<TaskCompletionSource<AdminResult>> _started = new();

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

        public void Open(string id, string dataFolder)
        {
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
            lock (_lock)
            {
                if (_closed != null)
                {
                    return;
                }

                _closed = result;
                foreach (var waiter in _stopWaiters)
                {
                    waiter.TrySetResult(result);
                }

                _stopWaiters.Clear();

                foreach (var waiter in _pending)
                {
                    waiter.TrySetResult(AdminResult.Refused("The server stopped before it could answer."));
                }

                _pending.Clear();

                foreach (var waiter in _started)
                {
                    waiter.TrySetResult(AdminResult.Refused("The server stopped before the command finished."));
                }

                _started.Clear();
            }

            _cancel?.Cancel();
            TryDeleteStaleSocket();
        }

        public void Dispose()
        {
            _cancel?.Cancel();
            _cancel?.Dispose();
        }

        private async Task AcceptLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(_address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(token);
                    var connection = pipe;
                    pipe = null;
                    _ = Task.Run(() => Serve(connection), CancellationToken.None);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    _logger.Log(LogLevel.Warn, $"The admin channel could not accept: {e.Message}");
                    await Task.Delay(1000, CancellationToken.None);
                }
                finally
                {
                    pipe?.Dispose();
                }
            }
        }

        private async Task Serve(NamedPipeServerStream pipe)
        {
            await using (pipe)
            {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                try
                {
                    var result = await Answer(await reader.ReadLineAsync());
                    await writer.WriteLineAsync(JsonFiles.ToLine(result));
                }
                catch (IOException)
                {
                    // The CLI went away before the answer.
                }
            }
        }

        private async Task<AdminResult> Answer(string line)
        {
            var request = Parse(line);
            if (request?.command == null)
            {
                return AdminResult.Refused("The request was not understood.");
            }

            var answer = new TaskCompletionSource<AdminResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (_closed != null)
                {
                    return request.command == AdminCommands.Stop ? _closed : AdminResult.Refused("The server has stopped.");
                }

                _pending.Add(answer);
            }

            _mainThread.Post(_ => Start(request, answer), null);
            return await answer.Task;
        }

        // On the main thread.
        private void Start(AdminRequest request, TaskCompletionSource<AdminResult> answer)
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

        private async Task AnswerAtTheEnd(Task<AdminResult> end, TaskCompletionSource<AdminResult> answer)
        {
            Finish(answer, await end);
        }

        // On any thread. Does nothing when Close was first: a command gets one answer.
        private void Finish(TaskCompletionSource<AdminResult> answer, AdminResult result)
        {
            lock (_lock)
            {
                if (_started.Remove(answer))
                {
                    answer.TrySetResult(result);
                }
            }
        }

        private static AdminRequest Parse(string line)
        {
            if (line == null || line.Length > MaxRequestChars)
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

        // A socket file left by a server that was killed would stop the next one listening.
        private void TryDeleteStaleSocket()
        {
            if (!OperatingSystem.IsWindows() && _address != null && File.Exists(_address))
            {
                File.Delete(_address);
            }
        }
    }
}
