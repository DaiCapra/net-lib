namespace Artmann.Net.Replication
{
    // One table, value or message in an update, for diagnostics.
    public readonly record struct UpdatePart(string Name, int Bytes, bool IsMessage);
}
