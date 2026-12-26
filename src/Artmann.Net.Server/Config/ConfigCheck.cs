namespace Artmann.Net.Server
{
    // The checks of server.json's values. The key is written as in the file, like "world.name".
    public static class ConfigCheck
    {
        public const int MaxTextLength = 64;

        public static void Section(string key, object? section)
        {
            if (section == null)
            {
                throw Wrong($"{key} must be a section {{ }}, not null.");
            }
        }

        public static void Text(string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTextLength)
            {
                throw Wrong($"{key} must be text of 1 to {MaxTextLength} characters.");
            }
        }

        public static void Password(string key, string? value)
        {
            if (value == null || value.Length > MaxTextLength)
            {
                throw Wrong($"{key} must be text of up to {MaxTextLength} characters, \"\" for none.");
            }
        }

        public static void Range(string key, int value, int min, int max)
        {
            if (value < min || value > max)
            {
                throw Wrong($"{key} is {value}, it must be {min} to {max}.");
            }
        }

        // For a check of the game's own.
        public static ServerConfigException Wrong(string message)
        {
            return new ServerConfigException($"{ServerConfigFile.FileName}: {message}");
        }
    }
}
