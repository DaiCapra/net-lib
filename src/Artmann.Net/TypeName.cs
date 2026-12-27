namespace Artmann.Net
{
    // The name a type goes under when a command or a message is sent as it. The host and its clients find their
    // handlers by it, so the type has the same name, namespace and all, on both.
    internal static class TypeName<T>
    {
        public static readonly string value = typeof(T).ToString();
    }
}
