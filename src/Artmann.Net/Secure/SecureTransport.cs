using System.Diagnostics.CodeAnalysis;

namespace Artmann.Net
{
    // An encrypted link over another one. The ends agree on keys first (NoiseHandshake) while their owners poll
    // TryReceive as ever; what is sent before that waits. Then each message is one of AES-GCM's: Noise's limit of
    // 64 KB to a message is not kept, since a world update can be megabytes. The link closes on anything that
    // isn't the far end's next message.
    // The close and its reason are the inner link's, so they are not protected: who is on the wire can fake them.
    public class SecureTransport : ITransport
    {
        // What a sealed message is longer by. The inner link's message limits count it too.
        public const int Overhead = NoiseCipher.TagBytes;

        // What may wait for the handshake, each message counted as sealed. A host sends one small message by then.
        private const int MaxWaitingBytes = 64 * 1024;

        private readonly ITransport _inner;
        private readonly bool _isClient;
        private readonly byte[]? _expectedServerKey;

        // Null on the client.
        private readonly SecureListener? _listener;

        // Null once done, or closed.
        private NoiseHandshake? _handshake;
        private NoiseCipher? _sending;
        private NoiseCipher? _receiving;

        private readonly Queue<byte[]> _waiting = new();
        private int _waitingBytes;

        // The keys are gone: closed here, or there and all that came before it is read.
        private bool _closed;

        private SecureTransport(ITransport inner, SecureKey? serverKey, SecureListener? listener, byte[]? expectedServerKey)
        {
            _inner = inner;
            _isClient = serverKey == null;
            _listener = listener;
            _expectedServerKey = (byte[]?)expectedServerKey?.Clone();
            _handshake = new NoiseHandshake(serverKey);
        }

        public bool IsConnected => !_closed && _inner.IsConnected;
        public string Address => _inner.Address;
        public NetDisconnectReason RemoteCloseReason => _inner.RemoteCloseReason;

        // The handshake is done. This and the next two stay as they are when the link closes.
        public bool IsSecured => ChannelBinding != null;

        // The server's public key, at both ends. Null until IsSecured.
        public byte[]? ServerKey { get; private set; }

        public byte[]? ChannelBinding { get; private set; }

        // Client: the server proved another key than the expected one, and the link is closed. Nothing was sent to it.
        public bool IsServerKeyWrong { get; private set; }

        // The link closed since this machine's own cryptography failed, and how: for the game's log. Null otherwise, also
        // when the far end sent something bad. A server's links are logged by their listener.
        public string? CryptoError { get; private set; }

        // A server's link with no handshake left to answer in this poll (SecureListener), or nobody to answer, leaves
        // the client's first message where it is.
        private bool CanRead => IsSecured || _isClient || (_listener.CanAnswer && _inner.IsConnected);

        // The client's end. expectedServerKey: the server's public key, stored from an earlier connect. Null takes
        // any key; the game stores ServerKey then.
        public static SecureTransport Client(ITransport inner, byte[]? expectedServerKey)
        {
            var link = new SecureTransport(inner, null, null, expectedServerKey);
            byte[] first;
            try
            {
                first = link._handshake.WriteFirst();
            }
            catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
            {
                link.Fail(e);
                return link;
            }

            inner.Send(first);
            return link;
        }

        internal static SecureTransport Server(ITransport inner, SecureKey key, SecureListener listener)
        {
            return new SecureTransport(inner, key, listener, null);
        }

        public void Send(byte[] message)
        {
            if (!IsConnected)
            {
                return;
            }

            if (!IsSecured)
            {
                Hold(message);
                return;
            }

            var cipher = new byte[message.Length + Overhead];
            try
            {
                if (!_sending.TryEncrypt(default, message, cipher))
                {
                    CloseBad("it used up its message numbers");
                    return;
                }
            }
            catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
            {
                Fail(e);
                return;
            }

            _inner.Send(cipher);
        }

        public void Flush()
        {
            _inner.Flush();
        }

        // Also reads what came before the far end closed.
        public bool TryReceive([NotNullWhen(true)] out byte[]? message)
        {
            message = null;
            while (!_closed && CanRead && _inner.TryReceive(out var frame))
            {
                if (IsSecured)
                {
                    return TryOpen(frame, out message);
                }

                Shake(frame);
            }

            if (!_inner.IsConnected)
            {
                DropKeys();
            }

            return false;
        }

        public void Close(NetDisconnectReason reason = NetDisconnectReason.Unknown)
        {
            DropKeys();
            _inner.Close(reason);
        }

        private void Hold(byte[] message)
        {
            _waitingBytes += Overhead;
            if (message.Length > MaxWaitingBytes - _waitingBytes)
            {
                CloseBad("too much waited for the handshake");
                return;
            }

            _waitingBytes += message.Length;
            _waiting.Enqueue(message);
        }

        private bool TryOpen(byte[] cipher, [NotNullWhen(true)] out byte[]? message)
        {
            message = null;
            if (cipher.Length >= Overhead)
            {
                var plain = new byte[cipher.Length - Overhead];
                try
                {
                    if (_receiving.TryDecrypt(default, cipher, plain))
                    {
                        message = plain;
                        return true;
                    }
                }
                catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
                {
                    Fail(e);
                    return false;
                }
            }

            CloseBad("it sent a message that can't be decrypted");
            return false;
        }

        // Each end has one message to read: the server answers it, and the client is done.
        private void Shake(byte[] frame)
        {
            byte[] answer = null;
            bool isDone;
            try
            {
                isDone = _isClient ? _handshake.TryFinish(frame) : _handshake.TryAnswer(frame, out answer);
            }
            catch (Exception e) when (NoiseHandshake.IsCryptoFailure(e))
            {
                Fail(e);
                return;
            }

            _sending = _isClient ? _handshake.ToServer : _handshake.ToClient;
            _receiving = _isClient ? _handshake.ToClient : _handshake.ToServer;
            if (!isDone)
            {
                CloseBad("its handshake is not a valid one");
                return;
            }

            if (_expectedServerKey != null && !_expectedServerKey.AsSpan().SequenceEqual(_handshake.ServerKey))
            {
                IsServerKeyWrong = true;
                Close();
                return;
            }

            if (answer != null)
            {
                _inner.Send(answer);
            }

            ServerKey = _handshake.ServerKey;
            ChannelBinding = _handshake.Hash;
            _handshake.Dispose();
            _handshake = null;
            while (_waiting.TryDequeue(out var message))
            {
                Send(message);
            }

            // Now, or the link's own timer makes the connect a little longer.
            _inner.Flush();
            _listener?.OnAnswered();
        }

        private void Fail(Exception exception)
        {
            CryptoError = $"{exception.GetType().Name}: {exception.Message}";
            Close();
            _listener?.OnCryptoFailed(CryptoError);
        }

        private void CloseBad(string reason)
        {
            Close();
            _listener?.OnBadLink(Address, reason);
        }

        private void DropKeys()
        {
            _closed = true;
            _handshake?.Dispose();
            _handshake = null;
            _sending?.Dispose();
            _sending = null;
            _receiving?.Dispose();
            _receiving = null;
            _waiting.Clear();
        }
    }
}
