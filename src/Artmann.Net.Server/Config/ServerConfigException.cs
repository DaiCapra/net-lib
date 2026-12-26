namespace Artmann.Net.Server
{
    // A config file the server can't run on. The message says which file and which key.
    public class ServerConfigException : Exception
    {
        public ServerConfigException(string message) : base(message)
        {
        }
    }
}
