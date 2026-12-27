using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Artmann.Net
{
    // Encrypts every link the inner listener takes (SecureTransport), as the server with this key. A client that
    // doesn't encrypt can't join: its link closes on its first message, or on the host's hello deadline.
    public class SecureListener : INetListener
    {
        // Handshakes answered between two polls, over all links. Each takes milliseconds of the host's frame, so
        // clients that keep connecting could stop the game. The others wait for the next poll.
        internal const int AnswersPerPoll = 2;

        // Longer text is cut in the log.
        private const int MaxLoggedLength = 200;

        private readonly INetListener _inner;
        private readonly SecureKey _key;
        private readonly ILogger? _logger;
        private int _answersLeft = AnswersPerPoll;
        private bool _isCryptoFailureLogged;

        // logger: gets a line for each link that closes on a bad message, and one when this machine's cryptography
        // fails. Null logs nothing.
        public SecureListener(INetListener inner, SecureKey key, ILogger? logger = null)
        {
            _inner = inner;
            _key = key;
            _logger = logger;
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

        internal void OnBadLink(string address, string reason)
        {
            _logger?.Log(LogLevel.Warn, $"Closed a link from {CleanForLog(address)}: {reason}");
        }

        // Once: where this machine can't do it, every link fails alike.
        internal void OnCryptoFailed(string error)
        {
            if (_isCryptoFailureLogged)
            {
                return;
            }

            _isCryptoFailureLogged = true;
            _logger?.Log(LogLevel.Error, $"Encryption failed on this machine, so players may be unable to join: {CleanForLog(error)}");
        }

        // The far end can have a part in the text: a line break or an escape code in it could forge a log line.
        private static string CleanForLog(string text)
        {
            var kept = text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate));
            return string.Concat(kept.Take(MaxLoggedLength));
        }
    }
}
