using System.Runtime.CompilerServices;
using Artmann.Net.LiteNet;

namespace Artmann.Net.Server.Tests
{
    internal static class TestSetup
    {
        // Or Windows asks about each test host.
        [ModuleInitializer]
        internal static void Init() => LiteNetListener.AlwaysLocal = true;
    }
}
