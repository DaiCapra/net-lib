using System.Runtime.InteropServices;

namespace Artmann.Net.Server
{
    // Ctrl+C, Ctrl+Break, SIGTERM (docker stop, systemd) and closing the window all stop
    // the server with a save. Closing the window ends the process when the handler
    // returns, so the handler waits for the save.
    internal sealed class ShutdownSignals : IDisposable
    {
        private readonly List<PosixSignalRegistration> _registrations = new();
        private readonly DedicatedServer _server;

        public ShutdownSignals(DedicatedServer server)
        {
            _server = server;
            _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal));
            _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGQUIT, OnSignal));
            _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal));
            _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal));
        }

        public void Dispose()
        {
            foreach (var registration in _registrations)
            {
                registration.Dispose();
            }
        }

        private void OnSignal(PosixSignalContext context)
        {
            context.Cancel = true;
            _server.StopAndWait();
        }
    }
}
