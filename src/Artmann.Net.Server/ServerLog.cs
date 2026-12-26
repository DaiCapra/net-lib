using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Artmann.Net.Server
{
    // Log lines to the window and to logs/server.log. A full file becomes server.1.log, the
    // one before server.2.log, up to the config's count.
    //
    // One thread writes the file and another the window. A slow console (or text selected in it, which
    // blocks writes) then never holds up the game, a save that logs, or the file.
    public class ServerLog : ILogger, IDisposable
    {
        private const int FlushWaitMs = 2000;
        private const long BytesPerMegabyte = 1024 * 1024;

        // A window that takes no lines misses those beyond this; the file has them.
        private const int MaxConsoleLines = 10000;

        // After a failure, how long until the next try.
        private const int ConsoleRetryMs = 10000;
        private const int RotateRetryMs = 60000;

        private readonly BlockingCollection<string> _lines = new();
        private readonly BlockingCollection<string> _consoleLines = new(MaxConsoleLines);
        private readonly Thread _writer;
        private readonly Thread _consoleWriter;
        private readonly string? _folder;
        private readonly int _maxFiles;
        private readonly long _maxBytes;
        private StreamWriter _file;
        private long _fileBytes;
        private long _nextRotateMs;

        // A null folder writes no file.
        public ServerLog(string? folder, int maxFiles, long maxBytes)
        {
            _folder = folder;
            _maxFiles = maxFiles;
            _maxBytes = maxBytes;
            _writer = new Thread(WriteLines) { IsBackground = true, Name = "Server log" };
            _consoleWriter = new Thread(WriteConsoleLines) { IsBackground = true, Name = "Server log window" };
            _writer.Start();
            _consoleWriter.Start();
        }

        // As server.json says. A null folder writes no file.
        public ServerLog(string? folder, LogConfig config) : this(folder, config.maxFiles, config.maxFileMegabytes * BytesPerMegabyte)
        {
            Level = config.level;
        }

        // Lines below it are left out.
        public ServerLogLevel Level { get; set; } = ServerLogLevel.Debug;

        public void Log(LogLevel level, string message)
        {
            var (least, name) = level switch
            {
                LogLevel.Error => (ServerLogLevel.Error, "ERROR"),
                LogLevel.Warn => (ServerLogLevel.Warning, "WARN "),
                _ => (ServerLogLevel.Information, "INFO "),
            };
            if (least < Level)
            {
                return;
            }

            try
            {
                _lines.Add(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {name} {Escape(message)}"));
            }
            catch (InvalidOperationException)
            {
                // A line logged while the log closes is dropped.
            }
        }

        // Writes what is queued, then closes the file.
        public void Dispose()
        {
            _lines.CompleteAdding();
            _writer.Join(FlushWaitMs);
            _consoleWriter.Join(FlushWaitMs);
        }

        // Text from a player can't act on the terminal or pass for a line of the log: control characters show as
        // their code, and the lines after the first (an exception's) are indented.
        private static string Escape(string message)
        {
            if (message == null || !message.Any(char.IsControl))
            {
                return message;
            }

            var text = new StringBuilder();
            foreach (var c in message.Replace("\r\n", "\n"))
            {
                if (c == '\n')
                {
                    text.Append(Environment.NewLine).Append("    ");
                }
                else if (char.IsControl(c) && c != '\t')
                {
                    text.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
                }
                else
                {
                    text.Append(c);
                }
            }

            return text.ToString();
        }

        private void WriteLines()
        {
            foreach (var line in _lines.GetConsumingEnumerable())
            {
                WriteToFile(line);
                _consoleLines.TryAdd(line);
            }

            CloseFile();
            _consoleLines.CompleteAdding();
        }

        // A closed or broken console is left alone for a while; the file goes on.
        private void WriteConsoleLines()
        {
            var nextTryMs = 0L;
            foreach (var line in _consoleLines.GetConsumingEnumerable())
            {
                if (Environment.TickCount64 < nextTryMs)
                {
                    continue;
                }

                try
                {
                    Console.WriteLine(line);
                }
                catch (Exception)
                {
                    nextTryMs = Environment.TickCount64 + ConsoleRetryMs;
                }
            }
        }

        private void WriteToFile(string line)
        {
            if (_folder == null)
            {
                return;
            }

            try
            {
                if (_file != null && _fileBytes >= _maxBytes && Environment.TickCount64 >= _nextRotateMs)
                {
                    _file.Dispose();
                    _file = null;
                    TryRotate();
                }

                _file ??= Open();
                _file.WriteLine(line);
                _fileBytes += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
            }
            catch (Exception e)
            {
                // A full disk or a locked folder must not take the server down with it. The
                // file is dropped, so the next line tries to open it again.
                CloseFile();
                _consoleLines.TryAdd($"Could not write the log file: {e.Message}");
            }
        }

        // Closing a broken file must not end the thread with an error.
        private void CloseFile()
        {
            try
            {
                _file?.Dispose();
            }
            catch (Exception)
            {
                // Already broken.
            }

            _file = null;
        }

        private StreamWriter Open()
        {
            Directory.CreateDirectory(_folder);
            var stream = new FileStream(PathOf(0), FileMode.Append, FileAccess.Write, FileShare.Read);
            _fileBytes = stream.Length;
            return new StreamWriter(stream) { AutoFlush = true };
        }

        // A file someone holds open can't be renamed: the log goes on in the full one for a while.
        private void TryRotate()
        {
            try
            {
                Rotate();
            }
            catch (Exception e)
            {
                _nextRotateMs = Environment.TickCount64 + RotateRetryMs;
                _consoleLines.TryAdd($"Could not start a new log file: {e.Message}");
            }
        }

        // server.log becomes server.1.log. The oldest goes one past the count, and is deleted once every other has
        // moved. A rename that failed leaves a gap, and the next try only moves the files before it.
        private void Rotate()
        {
            var free = 1;
            while (free < _maxFiles && File.Exists(PathOf(free)))
            {
                free++;
            }

            for (var i = free - 1; i >= 0; i--)
            {
                File.Move(PathOf(i), PathOf(i + 1), overwrite: true);
            }

            File.Delete(PathOf(_maxFiles));
        }

        private string PathOf(int index)
        {
            return Path.Combine(_folder, index == 0 ? "server.log" : $"server.{index}.log");
        }
    }
}
