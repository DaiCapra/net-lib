namespace Artmann.Net
{
    // Where the library writes its log lines. The game gives one to what it makes; without one, nothing is logged.
    public interface ILogger
    {
        void Log(LogLevel level, string message);
    }
}
