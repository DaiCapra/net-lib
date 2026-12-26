namespace Artmann.Net.Replication.Tests
{
    public class TestLog : ILogger
    {
        public readonly List<string> errors = new();

        public void Log(LogLevel level, string message)
        {
            if (level == LogLevel.Error)
            {
                errors.Add(message);
            }
        }
    }
}
