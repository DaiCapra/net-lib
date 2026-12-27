using System.Diagnostics;

namespace Artmann.Net
{
    public enum NetClientState
    {
        Idle,
        Connecting,

        // In the host's lobby: welcomed, waiting for the host to start the game.
        Lobby,
        Downloading,

        // The host's world is here; LoadWorld hands it to the game. Updates wait until then.
        Ready,
        Joined,
        Refused,
        Disconnected,
    }

    // Client: an admin login was answered, admin was given or ended, or the server stored a new key.
    public struct NetAdminState
    {
        public bool isAdmin;

        // The server promoted this player, and has now stored the public key made here for it: the private key, to
        // keep and log in with next time (LoginAdminKey), in place of an older one. A secret that never leaves the
        // player's machine. Null in every other change, also in the promotion itself, which comes a moment before:
        // an older key stays good until this one is here.
        public byte[] key;

        // The answer to LoginAdminKey.
        public bool isKeyLogin;

        // The answer to LoginAdmin (a typed password). Neither: the server promoted or demoted, or stored the key.
        public bool isPasswordLogin;
    }

    // A client's side of a session, with no game in it: the host's world and updates reach the game as bytes
    // (INetClientGame). Call Update every frame. Once the world is in (WorldReady), the game's load flow calls
    // LoadWorld, under its loading screen. From then on the game gets the host's updates, and sends its
    // commands with Send. A command or a message can also go as one of the game's types (Send<T>,
    // SendMessage<T>, OnMessage<T>); a codec turns it into bytes and back.
    public class ClientSession
    {
        // The host sends every send interval, even with nothing changed, so a gap this long
        // means it stalled or the link dropped. The default of NetLimits.hostSilentAfter.
        public const float HostSilentAfter = 1.5f;

        // Commands sent as a type are numbered from here, away from the numbers a game picks for its own.
        private const uint FirstTypedRequest = 0x8000_0000;

        private readonly INetClientGame _game;
        private readonly ILogger _logger;
        private readonly INetCodec _codec;
        private readonly NetFrames _frames;
        private readonly List<NetPlayer> _players = new();

        // When each command still waiting for its reply was sent (Stopwatch ticks), by request.
        private readonly Dictionary<uint, long> _sentAt = new();

        // What the game does with a message sent as a type, by the type's name.
        private readonly Dictionary<string, Action<byte[]>> _messages = new();

        // The commands sent as a type that wait for their reply, by request: who gets it, or null for nobody.
        private readonly Dictionary<uint, Action<byte[]>> _typedReplies = new();
        private uint _nextTypedRequest = FirstTypedRequest;

        // Frames that arrive once the snapshot is in, handled after LoadWorld.
        private readonly List<byte[]> _held = new();
        private readonly NetLimits _limits;
        private readonly PartAssembly _joinParts;
        private readonly PasswordProof _passwordProof = new();
        private float _sinceSnapshotProgress;
        private float _sinceHostFrame;

        // The game can leave, or connect again, from inside anything the session calls: whoever called compares
        // this, and leaves the rest of its work when the link is another.
        private ITransport _link;

        // Waiting for the host's challenge.
        private HelloMessage _hello;
        private string _password;

        // The admin login waiting for a challenge: one of the two, or neither.
        private string _adminPassword;
        private byte[] _adminLoginKey;
        private bool _isAdminChallengeAsked;
        private AdminLogin _sentLogin;

        // The private key made for the promotion of this number, until the host says whether it stored the public one.
        // Null when none waits.
        private byte[] _pendingKey;
        private int _pendingKeyAsk;

        // logger: null logs nothing. limits: null keeps the defaults. codec: for what is sent as one of the game's
        // types, the same as the host's; null is NetCodec.
        public ClientSession(INetClientGame game, ILogger logger = null, NetLimits limits = null, INetCodec codec = null)
        {
            _game = game;
            _logger = logger;
            _codec = codec ?? NetCodec.Default;
            _limits = limits ?? new NetLimits();
            _frames = new NetFrames(_limits.maxHostMessageBytes);
            _joinParts = new PartAssembly(_limits.maxSnapshotBytes);
        }

        // The host said who is in the session (Players).
        public event Action PlayersChanged;

        // The host's lobby state changed (Lobby).
        public event Action LobbyChanged;

        // The host's world has arrived; LoadWorld can hand it to the game. A lobby player's game
        // starts loading here.
        public event Action WorldReady;

        // The host stopped sending (a hitch or a dropped link), and is sending again.
        public event Action HostSilent;
        public event Action HostBack;

        // A promotion comes in two: admin now, then the key to keep, once the server has stored its half. The second
        // doesn't come when the server could not.
        public event Action<NetAdminState> AdminChanged;

        // The host answered an admin command: whether it worked, and what it said.
        public event Action<bool, string> AdminReplied;

        // The session ended: refused, left on purpose, or the link dropped. The last is true when the link
        // dropped while joined (not refused, not left on purpose). State says how it ended.
        public event Action<NetRefusal, NetDisconnectReason, bool> Disconnected;

        // An update of this many bytes came off the link. It reaches the game now, or after LoadWorld.
        public event Action<int> UpdateReceived;

        public NetClientState State { get; private set; }
        public NetRefusal Refusal { get; private set; }

        // The host's game version when it refused this one, else null.
        public string HostVersion { get; private set; }
        public int PlayerId { get; private set; }

        // The host's lobby state (the game's bytes) while in the lobby; null otherwise.
        public byte[] Lobby { get; private set; }
        public IReadOnlyList<NetPlayer> Players => _players;

        // Download progress of the join snapshot.
        public int SnapshotBytesReceived => _joinParts.Received;
        public int SnapshotBytesTotal => _joinParts.Total;
        public bool IsSnapshotQueued { get; private set; }
        public int SnapshotQueueUpdates { get; private set; }

        // Time from sending the last answered command to its reply.
        public float LastRoundTripMs { get; private set; }
        public bool IsHostSilent { get; private set; }

        // The host lets players log in as admin: it takes an admin password, or has the keys of promoted players
        // (PasswordGate.HasAdminLogin). IsAdmin: this player is one.
        public bool HostHasAdmin { get; private set; }
        public bool IsAdmin { get; private set; }

        // The hello goes out when the host's challenge arrives, with a proof of the password and the
        // game's fingerprint. Once per session: a rejoin is a new session.
        public void Connect(ITransport link, HelloMessage hello, string password)
        {
            Disconnect();

            // The game connected from inside Disconnected: this call replaces that link too.
            if (_link != null)
            {
                DropLink(NetDisconnectReason.Unknown);
            }

            _link = link;
            _sinceSnapshotProgress = 0f;
            State = NetClientState.Connecting;
            Refusal = NetRefusal.None;
            HostVersion = null;
            PlayerId = 0;
            _players.Clear();
            _hello = hello;
            _password = password;
        }

        // The same, with a hello made from the player's name and colour ('#' and 6 or 8 hex digits, or none).
        public void Connect(ITransport link, string name, string password = "", string color = "")
        {
            Connect(link, new HelloMessage { protocol = NetProtocol.Version, name = name, color = color }, password);
        }

        public void Disconnect()
        {
            if (_link != null)
            {
                End(NetClientState.Idle);
            }
        }

        public void Update(float deltaSeconds)
        {
            if (_link == null)
            {
                return;
            }

            var link = _link;
            _sinceSnapshotProgress += deltaSeconds;
            if (State == NetClientState.Joined)
            {
                _sinceHostFrame += deltaSeconds;
            }

            ReadFrames();
            if (_link != link)
            {
                return;
            }

            if (State == NetClientState.Joined)
            {
                // After reading: a client hitch with frames already waiting is not a silent host.
                WatchForSilence();
                if (_link != link)
                {
                    return;
                }
            }

            if (!_link.IsConnected)
            {
                End(NetClientState.Disconnected);
            }
        }

        // Hands the host's world to the game (INetClientGame.OnSnapshot), then what arrived since.
        // False when the world could not load, or the session ended on what arrived since; it is ended then.
        public bool LoadWorld()
        {
            if (State != NetClientState.Ready)
            {
                return false;
            }

            var link = _link;
            ReadFrames();
            if (_link != link)
            {
                return false;
            }

            var isLoaded = link.IsConnected && TryLoadSnapshot();
            if (_link != link)
            {
                return false;
            }

            if (!isLoaded)
            {
                End(NetClientState.Disconnected);
                return false;
            }

            _joinParts.Clear();
            State = NetClientState.Joined;

            // A frame can end the session: that clears _held.
            for (var i = 0; i < _held.Count; i++)
            {
                Handle(_held[i], isHeld: true);
            }

            if (_link != link)
            {
                return false;
            }

            _held.Clear();
            return true;
        }

        // A command, as the game's bytes, under a number the game picks. The reply comes back with
        // the same number (INetClientGame.OnReply). Only while joined. A game that also sends commands as types
        // picks its numbers under 2^31: the session numbers those from there.
        public void Send(uint request, byte[] command)
        {
            if (State != NetClientState.Joined)
            {
                return;
            }

            _sentAt[request] = Stopwatch.GetTimestamp();
            Send(NetMessageKind.Command, new CommandMessage { request = request, bytes = command });
        }

        // A command as one of the game's types: it goes to the handler the host's game gave for T
        // (HostSession.OnCommand<T>). The session numbers it, and its reply does not come to
        // INetClientGame.OnReply. Sent as T, also when the command is of a type derived from it. Only while
        // joined.
        public void Send<T>(T command)
        {
            SendTyped(command, null);
        }

        // The same, and onReply gets what the host's handler returned (HostSession.OnCommand<T, TReply>), after
        // the update with the command's result.
        public void Send<T, TReply>(T command, Action<TReply> onReply)
        {
            SendTyped(command, bytes => onReply(_codec.Read<TReply>(bytes)));
        }

        // The game's own message to the host's game. Only while joined.
        public void SendMessage(byte[] message)
        {
            if (State == NetClientState.Joined)
            {
                _link.Send(_frames.Wrap(NetMessageKind.Message, message));
            }
        }

        // The same, as one of the game's types: it goes to the handler the host's game gave for T
        // (HostSession.OnMessage<T>).
        public void SendMessage<T>(T message)
        {
            if (State == NetClientState.Joined)
            {
                Send(NetMessageKind.Typed, new TypedMessage { type = TypeName<T>.value, bytes = _codec.Write(message) });
            }
        }

        // What the game does with a message the host sent as this type (HostSession.Send<T> and SendAll<T>). One
        // handler per type: a later one takes the first one's place. Give them before connecting: a message of
        // a type without a handler ends the session.
        public void OnMessage<T>(Action<T> handler)
        {
            _messages[TypeName<T>.value] = bytes => handler(_codec.Read<T>(bytes));
        }

        // Puts what was sent on the wire now, so a click doesn't wait for the link's own timer.
        public void Flush()
        {
            _link?.Flush();
        }

        // The host answers with a challenge; the password itself never goes out. A login still waiting for its
        // challenge is replaced, here and in LoginAdminKey: only the latest is answered.
        public void LoginAdmin(string password)
        {
            if (_link == null)
            {
                return;
            }

            _adminPassword = password ?? "";
            _adminLoginKey = null;
            AskAdminChallenge();
        }

        // With the private key kept since the server promoted this player (NetAdminState.key). The key itself never
        // goes out. One that can't be read, such as an older version's, is refused like one the server doesn't know.
        public void LoginAdminKey(byte[] key)
        {
            if (_link == null || key == null)
            {
                return;
            }

            _adminLoginKey = key;
            _adminPassword = null;
            AskAdminChallenge();
        }

        // Argument is null for a command that takes none.
        public void SendAdminCommand(string command, string argument = null)
        {
            Send(NetMessageKind.AdminCommand, new AdminCommandMessage { command = command, argument = argument });
        }

        // One at a time: the host keeps only the last challenge it sent, so an answer to an earlier one is a wrong
        // proof. Until it has the hello it reads nothing else, so an earlier login is asked for after it.
        private void AskAdminChallenge()
        {
            var hasLogin = _adminPassword != null || _adminLoginKey != null;
            if (hasLogin && _hello == null && !_isAdminChallengeAsked)
            {
                _isAdminChallengeAsked = true;
                Send(NetMessageKind.AdminChallengeRequest, 0);
            }
        }

        private void Send<T>(NetMessageKind kind, T body)
        {
            _link?.Send(_frames.EncodePlain(kind, body));
        }

        private void SendTyped<T>(T command, Action<byte[]> onReply)
        {
            if (State != NetClientState.Joined)
            {
                return;
            }

            // Written first: a command that can't be written leaves nothing waiting.
            var bytes = _codec.Write(command);
            var request = _nextTypedRequest;

            // Past the last number it starts over.
            _nextTypedRequest = Math.Max(request + 1, FirstTypedRequest);
            _typedReplies[request] = onReply;
            _sentAt[request] = Stopwatch.GetTimestamp();
            Send(NetMessageKind.Command, new CommandMessage { request = request, bytes = bytes, type = TypeName<T>.value });
        }

        private void ReadFrames()
        {
            var link = _link;
            while (_link == link && link.TryReceive(out var frame))
            {
                Handle(frame, isHeld: false);
            }
        }

        // Whatever the host sends, a bad frame ends the session instead of throwing out of Update. So does a game
        // that throws on one: the frame is off the link, and would be missing.
        private void Handle(byte[] frame, bool isHeld)
        {
            var link = _link;
            try
            {
                if (isHeld || TakeIn(frame))
                {
                    HandleFrame(frame);
                }
            }
            catch (Exception e)
            {
                Log(LogLevel.Error, $"Host sent a frame that could not be handled: {e}");
                if (link != null && _link == link)
                {
                    End(NetClientState.Disconnected);
                }
            }
        }

        // A frame just off the link. False when there is nothing more to do with it now: the game left, or it is held.
        // Ready: the rest is held until the world is loaded, but still read, so a lost host shows.
        private bool TakeIn(byte[] frame)
        {
            var link = _link;
            HeardFromHost();
            if (_link == link && _frames.KindOf(frame) == NetMessageKind.Update)
            {
                UpdateReceived?.Invoke(frame.Length - 1);
            }

            if (_link != link)
            {
                return false;
            }

            if (State == NetClientState.Ready)
            {
                _held.Add(frame);
                return false;
            }

            return true;
        }

        private void HandleFrame(byte[] frame)
        {
            switch (_frames.KindOf(frame))
            {
                case NetMessageKind.Challenge:
                    OnChallenge(_frames.Decode<ChallengeMessage>(frame));
                    break;
                case NetMessageKind.Lobby:
                    Lobby = _frames.Decode<LobbyMessage>(frame).state ?? Array.Empty<byte>();
                    LobbyChanged?.Invoke();
                    break;
                case NetMessageKind.Welcome:
                    OnWelcome(_frames.Decode<WelcomeMessage>(frame));
                    break;
                case NetMessageKind.Refused:
                    var refused = _frames.Decode<RefusedMessage>(frame);
                    Refusal = (NetRefusal)refused.reason;
                    HostVersion = refused.version;
                    End(NetClientState.Refused);
                    break;
                case NetMessageKind.SnapshotQueued:
                    IsSnapshotQueued = true;
                    SnapshotQueueUpdates++;
                    break;
                case NetMessageKind.SnapshotPart:
                    OnSnapshotPart(_frames.Decode<SnapshotPartMessage>(frame));
                    break;
                case NetMessageKind.Update:
                    OnUpdate(_frames.BodyOf(frame));
                    break;
                case NetMessageKind.Reply:
                    OnReply(_frames.Decode<ReplyMessage>(frame));
                    break;
                case NetMessageKind.Message:
                    _game.OnMessage(_frames.BodyOf(frame));
                    break;
                case NetMessageKind.Typed:
                    OnTyped(_frames.Decode<TypedMessage>(frame));
                    break;
                case NetMessageKind.Players:
                    SetPlayers(_frames.Decode<PlayersMessage>(frame).players);
                    break;
                case NetMessageKind.AdminChallenge:
                    OnAdminChallenge(_frames.Decode<ChallengeMessage>(frame));
                    break;
                case NetMessageKind.AdminState:
                    OnAdminState(_frames.Decode<AdminStateMessage>(frame));
                    break;
                case NetMessageKind.AdminKeyAnswer:
                    OnAdminKeyAnswer(_frames.Decode<AdminKeyAnswerMessage>(frame));
                    break;
                case NetMessageKind.AdminReply:
                    var reply = _frames.Decode<AdminReplyMessage>(frame);
                    AdminReplied?.Invoke(reply.ok, reply.message);
                    break;
            }
        }

        // Only the first challenge is answered: the password is forgotten once used.
        private void OnChallenge(ChallengeMessage challenge)
        {
            if (_hello == null)
            {
                return;
            }

            if (!_passwordProof.IsNonce(challenge.nonce))
            {
                Log(LogLevel.Error, "Host sent an invalid challenge");
                End(NetClientState.Disconnected);
                return;
            }

            var link = _link;
            var fingerprint = _game.Fingerprint();
            if (_link != link)
            {
                return;
            }

            var key = _passwordProof.KeyOf(_password, challenge.salt);
            _hello.proof = _passwordProof.JoinProofOf(key, challenge.nonce, _link.ChannelBinding);
            _hello.fingerprint = fingerprint;
            Send(NetMessageKind.Hello, _hello);
            _hello = null;
            _password = null;
            AskAdminChallenge();
        }

        private void OnAdminChallenge(ChallengeMessage challenge)
        {
            if (!_isAdminChallengeAsked)
            {
                return;
            }

            _isAdminChallengeAsked = false;
            var password = _adminPassword;
            var privateKey = _adminLoginKey;
            _adminPassword = null;
            _adminLoginKey = null;
            _sentLogin = privateKey != null ? AdminLogin.Key : AdminLogin.Password;
            if (!_passwordProof.IsNonce(challenge.nonce))
            {
                // Not answered, so the host won't either: the login failed.
                Log(LogLevel.Error, "Host sent an invalid admin challenge");
                OnAdminState(new AdminStateMessage { isAdmin = IsAdmin, isLoginAnswer = true });
                return;
            }

            Send(NetMessageKind.AdminLogin, privateKey != null ? KeyLogin(privateKey, challenge) : PasswordLogin(password, challenge));
        }

        private AdminLoginMessage PasswordLogin(string password, ChallengeMessage challenge)
        {
            var key = _passwordProof.AdminKeyOf(password, challenge.salt);
            return new AdminLoginMessage { proof = _passwordProof.AdminProofOf(key, challenge.nonce, _link.ChannelBinding) };
        }

        // A key that can't be read goes without a proof: the host refuses it, and the game hears that as ever.
        private AdminLoginMessage KeyLogin(byte[] privateKey, ChallengeMessage challenge)
        {
            _passwordProof.TrySignAdmin(privateKey, challenge.nonce, _link.ChannelBinding, out var publicKey, out var signature);
            return new AdminLoginMessage { proof = signature, isKey = true, publicKey = publicKey };
        }

        private void OnAdminState(AdminStateMessage state)
        {
            IsAdmin = state.isAdmin;
            var change = new NetAdminState { isAdmin = IsAdmin };
            if (state.isAdmin && state.keyAsk != 0)
            {
                var (privateKey, publicKey) = _passwordProof.NewAdminKeys();
                _pendingKey = privateKey;
                _pendingKeyAsk = state.keyAsk;
                Send(NetMessageKind.AdminKey, new AdminKeyMessage { ask = state.keyAsk, publicKey = publicKey });
            }

            // A promotion or demotion can come while a login waits for its answer, and is not that answer.
            if (state.isLoginAnswer)
            {
                change.isKeyLogin = _sentLogin == AdminLogin.Key;
                change.isPasswordLogin = _sentLogin == AdminLogin.Password;
                _sentLogin = AdminLogin.None;
            }

            AdminChanged?.Invoke(change);
        }

        // The game gets the key only now: one that the server didn't store must not take the place of one that works.
        private void OnAdminKeyAnswer(AdminKeyAnswerMessage answer)
        {
            // Of an earlier promotion, or of none.
            if (_pendingKey == null || answer.ask != _pendingKeyAsk)
            {
                return;
            }

            var key = _pendingKey;
            _pendingKey = null;
            if (answer.isStored)
            {
                AdminChanged?.Invoke(new NetAdminState { isAdmin = IsAdmin, key = key });
            }
        }

        // Once per link, in answer to the hello.
        private void OnWelcome(WelcomeMessage welcome)
        {
            if (State != NetClientState.Connecting)
            {
                Log(LogLevel.Error, "Host sent a second welcome");
                End(NetClientState.Disconnected);
                return;
            }

            PlayerId = welcome.playerId;
            HostHasAdmin = welcome.hasAdmin;
            var link = _link;
            SetPlayers(welcome.players);
            if (_link != link)
            {
                return;
            }

            State = welcome.inLobby ? NetClientState.Lobby : NetClientState.Downloading;
        }

        // The first part ends the lobby: the host started the game. One world per link, after the welcome.
        private void OnSnapshotPart(SnapshotPartMessage part)
        {
            if (State != NetClientState.Lobby && State != NetClientState.Downloading)
            {
                Log(LogLevel.Error, $"Host sent a snapshot part while {State}");
                End(NetClientState.Disconnected);
                return;
            }

            IsSnapshotQueued = false;
            if (State == NetClientState.Lobby)
            {
                State = NetClientState.Downloading;
                Lobby = null;
            }

            if (!_joinParts.Add(part))
            {
                Log(LogLevel.Error, "Host sent an invalid snapshot part");
                End(NetClientState.Disconnected);
                return;
            }

            if (_joinParts.IsComplete || _sinceSnapshotProgress >= _limits.snapshotProgressSeconds)
            {
                Send(NetMessageKind.SnapshotProgress, _joinParts.Received);
                _sinceSnapshotProgress = 0f;
            }

            if (_joinParts.IsComplete)
            {
                State = NetClientState.Ready;
                WorldReady?.Invoke();
            }
        }

        // An update the game could not apply leaves its world unlike the host's, and every later update
        // builds on it: the session ends, and the game joins again for a whole world.
        private void OnUpdate(byte[] update)
        {
            var link = _link;
            bool applied;
            try
            {
                applied = _game.OnUpdate(update);
            }
            catch (Exception e)
            {
                Log(LogLevel.Error, $"Update could not be applied: {e}");
                applied = false;
            }

            if (!applied && _link == link)
            {
                End(NetClientState.Disconnected, NetDisconnectReason.OutOfSync);
            }
        }

        private bool TryLoadSnapshot()
        {
            try
            {
                return _game.OnSnapshot(_joinParts.Bytes);
            }
            catch (Exception e)
            {
                Log(LogLevel.Error, $"Join snapshot could not be read: {e}");
                return false;
            }
        }

        private void OnReply(ReplyMessage reply)
        {
            if (_sentAt.Remove(reply.request, out var sentAt))
            {
                LastRoundTripMs = (float)Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
            }

            var bytes = reply.bytes ?? Array.Empty<byte>();
            if (_typedReplies.Remove(reply.request, out var onReply))
            {
                onReply?.Invoke(bytes);
            }
            else
            {
                _game.OnReply(reply.request, bytes);
            }
        }

        private void OnTyped(TypedMessage message)
        {
            if (message.type != null && _messages.TryGetValue(message.type, out var handler))
            {
                handler(message.bytes ?? Array.Empty<byte>());
                return;
            }

            Log(LogLevel.Error, $"Host sent a message '{message.type}' that the game has no handler for");
            End(NetClientState.Disconnected);
        }

        // A message without its list is ignored.
        private void SetPlayers(List<NetPlayer> players)
        {
            if (players == null)
            {
                return;
            }

            if (players.Contains(null))
            {
                Log(LogLevel.Error, "Host sent an invalid player list");
                End(NetClientState.Disconnected);
                return;
            }

            _players.Clear();
            _players.AddRange(players);
            PlayersChanged?.Invoke();
        }

        private void HeardFromHost()
        {
            _sinceHostFrame = 0f;
            if (IsHostSilent)
            {
                IsHostSilent = false;
                HostBack?.Invoke();
            }
        }

        private void WatchForSilence()
        {
            if (!IsHostSilent && _sinceHostFrame >= _limits.hostSilentAfter)
            {
                IsHostSilent = true;
                HostSilent?.Invoke();
            }
        }

        // why: this end's own reason, which the host is told too; without one, a dropped link's is what the host
        // closed it with, and the host is told nothing.
        private void End(NetClientState state, NetDisconnectReason? why = null)
        {
            var lost = State == NetClientState.Joined && state == NetClientState.Disconnected;
            var reason = why ?? (state == NetClientState.Disconnected ? _link.RemoteCloseReason : NetDisconnectReason.Unknown);
            DropLink(why ?? NetDisconnectReason.Unknown);
            State = state;
            Disconnected?.Invoke(Refusal, reason, lost);
        }

        // Closes the link and forgets what belonged to it.
        private void DropLink(NetDisconnectReason reason)
        {
            _link.Close(reason);
            _link = null;
            _hello = null;
            _password = null;
            _adminPassword = null;
            _adminLoginKey = null;
            _isAdminChallengeAsked = false;
            _sentLogin = AdminLogin.None;

            // A link that drops after the host stored the key, and before its answer came, loses the key: the player
            // has to be promoted again.
            _pendingKey = null;
            HostHasAdmin = false;
            IsAdmin = false;
            Lobby = null;
            IsSnapshotQueued = false;
            SnapshotQueueUpdates = 0;
            _joinParts.Clear();
            _sentAt.Clear();
            _typedReplies.Clear();
            _held.Clear();
            _sinceHostFrame = 0f;
            IsHostSilent = false;
        }

        private void Log(LogLevel level, string message)
        {
            _logger?.Log(level, message);
        }

        // Which admin login is waiting for the host's answer.
        private enum AdminLogin
        {
            None,
            Password,
            Key,
        }
    }
}
