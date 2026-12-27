using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // Encrypts every link the inner listener takes (SecureTransport), as the server with this key. A client that
    // doesn't encrypt can't join: its link closes on its first message, or on the host's hello deadline.
    public class SecureListener : INetListener
    {
        // Handshakes answered between two polls, over all links. Each takes milliseconds of the host's frame, so
        // clients that keep connecting could stop the game. The others wait for the next poll.
        internal const int AnswersPerPoll = 2;

        private readonly INetListener _inner;
        private readonly SecureKey _key;
        private int _answersLeft = AnswersPerPoll;

        public SecureListener(INetListener inner, SecureKey key)
        {
            _inner = inner;
            _key = key;
        }

        internal bool CanAnswer => _answersLeft > 0;

        public bool TryAccept([NotNullWhen(true)] out ITransport? link)
        {
            link = _inner.TryAccept(out var accepted) ? SecureTransport.Server(accepted, _key, this) : null;
            return link != null;
        }

        public void Poll()
        {
            _answersLeft = AnswersPerPoll;
            _inner.Poll();
        }

        public void Flush()
        {
            _inner.Flush();
        }

        public void Stop()
        {
            _inner.Stop();
        }

        // A link answered its client. The session doesn't know something was sent, so it wouldn't flush.
        internal void OnAnswered()
        {
            _answersLeft--;
            _inner.Flush();
        }
    }
}
