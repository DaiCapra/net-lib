using System.Collections.Concurrent;
using System.Text;

namespace Artmann.Net.Server
{
    // Log lines to the window and to logs/server.log. A full file becomes server.1.log, the
    // one before server.2.log, up to the config's count.
    //
    // One writer thread does the writing. A slow console (or text selected in it, which
    // blocks writes) then never holds up the game or a save that logs.
    public class ServerLog : ILogger, IDisposable
    {
        private const string FileName = "server";
        private const string Extension = ".log";
        private const int FlushWaitMs = 2000;
        private const long BytesPerMegabyte = 1024 * 1024;

        private readonly BlockingCollection<string> _lines = new();
        private readonly Thread _writer;
        private readonly string? _folder;
        private readonly int _maxFiles;
        private readonly long _maxBytes;
        private StreamWriter _file;
        private long _fileBytes;
        private bool _isConsoleBroken;

        // A null folder writes no file.
        public ServerLog(string? folder, int maxFiles, long maxBytes)
        {
            _folder = folder;
            _maxFiles = maxFiles;
            _maxBytes = maxBytes;
            _writer = new Thread(WriteLines) { IsBackground = true, Name = "Server log" };
            _writer.Start();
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
            if (least >= Level)
            {
                Add(name, message);
            }
        }

        // Writes what is queued, then closes the file.
        public void Dispose()
        {
            _lines.CompleteAdding();
            _writer.Join(FlushWaitMs);
        }

        // A line logged while the log closes is dropped.
        private void Add(string level, string message)
        {
            try
            {
                _lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}");
            }
            catch (InvalidOperationException)
            {
                // Closed.
            }
        }

        private void WriteLines()
        {
            foreach (var line in _lines.GetConsumingEnumerable())
            {
                WriteToConsole(line);
                WriteToFile(line);
            }

            try
            {
                _file?.Dispose();
            }
            catch (Exception)
            {
                // Closing a broken file must not end the thread with an error.
            }
        }

        // A closed or broken console stops being written to; the file goes on.
        private void WriteToConsole(string line)
        {
            if (_isConsoleBroken)
            {
                return;
            }

            try
            {
                Console.WriteLine(line);
            }
            catch (Exception)
            {
                _isConsoleBroken = true;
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
                if (_file != null && _fileBytes >= _maxBytes)
                {
                    _file.Dispose();
                    _file = null;
                    Rotate();
                }

                _file ??= Open();
                _file.WriteLine(line);
                _fileBytes += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
            }
            catch (Exception e)
            {
                // A full disk or a locked folder must not take the server down with it. The
                // file is dropped, so the next line tries to open it again.
                try
                {
                    _file?.Dispose();
                }
                catch (Exception)
                {
                    // Already broken.
                }

                _file = null;
                WriteToConsole($"Could not write the log file: {e.Message}");
            }
        }

        private StreamWriter Open()
        {
            Directory.CreateDirectory(_folder);
            var stream = new FileStream(PathOf(0), FileMode.Append, FileAccess.Write, FileShare.Read);
            _fileBytes = stream.Length;
            return new StreamWriter(stream) { AutoFlush = true };
        }

        // server.log becomes server.1.log; the oldest beyond the count goes.
        private void Rotate()
        {
            File.Delete(PathOf(_maxFiles - 1));
            for (var i = _maxFiles - 2; i >= 0; i--)
            {
                if (File.Exists(PathOf(i)))
                {
                    File.Move(PathOf(i), PathOf(i + 1));
                }
            }
        }

        private string PathOf(int index)
        {
            var name = index == 0 ? FileName + Extension : $"{FileName}.{index}{Extension}";
            return Path.Combine(_folder, name);
        }
    }
}
