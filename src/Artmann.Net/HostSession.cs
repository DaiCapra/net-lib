using System.Globalization;
using System.Net;
using System.Text;

namespace Artmann.Net
{
    public class NetHostSettings
    {
        public int maxPlayers = 4;
        public int maxWorldUploads = 1;
        public string password;
        public string hostName = "";
        public string hostColor = "";

        // False on a dedicated server: the host doesn't play, so there is no player 0 and
        // every slot is a client's.
        public bool hasHostPlayer = true;

        // Players who know it run admin commands through admin. Empty turns off the password login only: promoted
        // players still log in with their keys. Without an admin there is no login at all.
        public string adminPassword = "";
        public INetAdmin admin;

        // Addresses refused at hello. Null bans nobody.
        public INetBans bans;

        public NetLimits limits = new();
    }

    // The host's side of a session, with no game in it: the world, its updates and what players ask for pass
    // as the game's bytes (INetHostGame). Call Receive before the game's tick, so commands that arrived run in
    // the same frame, and Update after it, paused or not (Update receives too when Receive wasn't called).
    // A client says Hello, gets Welcome and the world, then updates. In a lobby (OpenLobby) the world waits
    // for StartGame, so players can gather before it exists. A command's reply goes out after the update of
    // the same frame. A command or a message can also come as one of the game's types, to the handler the game
    // gave for that type (OnCommand, OnMessage); a codec turns it into bytes and back.
    public class HostSession
    {
        // Updates go out 20 times a second. Counts of updates that stand for a time use SendsPerSecond.
        public const float SendIntervalSeconds = 0.05f;
        public const int SendsPerSecond = 20;

        // Longer text from a client is cut in the log.
        private const int MaxLoggedLength = 200;

        private static readonly byte[] SnapshotQueuedFrame = { (byte)NetMessageKind.SnapshotQueued };
        private static readonly byte[] IdleFrame = { (byte)NetMessageKind.Idle };

        // Seconds between updates. 0 sends every frame.
        public float sendInterval = SendIntervalSeconds;

        private readonly INetHostGame _game;
        private readonly ILogger _logger;
        private readonly INetCodec _codec;

        // Reads what clients sent.
        private readonly INetCodec _clientCodec;
        private readonly NetFrames _frames = new();

        // What the game does with a command or a message sent as a type, by the type's name. A command's gives
        // the reply's bytes.
        private readonly Dictionary<string, Func<int, byte[], byte[]>> _commands = new();
        private readonly Dictionary<string, Action<int, byte[]>> _messages = new();
        private readonly List<HostPeer> _peers = new();
        private readonly List<NetPlayer> _players = new();

        // When each address (NetAddress.KeyOf) may get a world again, on _snapshotClock.
        private readonly Dictionary<string, double> _nextSnapshots = new();
        private double _snapshotClock;
        private PasswordGate _passwords;
        private INetListener _listener;
        private NetHostSettings _settings;
        private NetLimits _limits;
        private NetPlayer _hostPlayer;
        private int _nextPlayerId = 1;

        // Goes up when a session stops. The game can stop it, or start another, from inside anything the session
        // calls: whoever called compares this, and leaves the rest of its work when the session is another.
        private int _session;

        // Why the session is stopping, while it is.
        private NetDisconnectReason? _stopReason;
        private float _sendTimer;
        private bool _received;
        private bool _needsFlush;
        private bool _playersChanged;

        // This frame's round of updates went out already, ahead of a world.
        private bool _roundSent;

        // The game's lobby state, sent to every lobby player.
        // Written when first sent: a host alone in its lobby writes none.
        private Func<byte[]> _writeLobby;
        private byte[] _lobbyState;

        // logger: null logs nothing. codec: for what is sent as one of the game's types; null is NetCodec.
        public HostSession(INetHostGame game, ILogger logger = null, INetCodec codec = null)
        {
            _game = game;
            _logger = logger;
            _codec = codec ?? NetCodec.Default;
            _clientCodec = codec ?? NetCodec.Untrusted;
        }

        // A player was accepted into the lobby or the running game.
        public event Action<NetPlayer> PlayerJoined;

        // A joined player left, or the host stopped: the player's id, and how many are still connected.
        public event Action<int, int> PlayerLeft;

        // Someone joined or left, or became admin. After PlayerLeft.
        public event Action PlayersChanged;

        // The world went to this player. A message sent now reaches them after it.
        public event Action<int> WorldSent;

        // A reply went on the link: the player's id and the request.
        public event Action<int, uint> ReplySent;

        public bool IsListening => _listener != null;

        // Players are gathering; the game hasn't started (OpenLobby until StartGame).
        public bool IsInLobby { get; private set; }

        public int UpdatesSent { get; private set; }

        // The host first, then every joined client.
        public IReadOnlyList<NetPlayer> Players => _players;

        // Unlike Players, this reflects disconnects even during PlayerLeft,
        // before the published player list is rebuilt.
        private int ConnectedPlayerCount => (IsListening && _settings.hasHostPlayer ? 1 : 0) + ClientCount;

        // Joined players on a link, so not the host's own.
        public int ClientCount
        {
            get
            {
                var count = 0;
                foreach (var peer in _peers)
                {
                    if (peer.IsJoined)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        public void Listen(INetListener listener, NetHostSettings settings)
        {
            Stop();

            // The game listened from inside PlayerLeft: this call replaces that session too.
            while (_listener != null)
            {
                Stop();
            }

            _listener = listener;
            _settings = settings;
            _limits = settings.limits;
            _hostPlayer = new NetPlayer { id = 0, name = settings.hostName, color = settings.hostColor, isHost = true };
            _nextPlayerId = 1;
            _sendTimer = 0f;
            _passwords = new PasswordGate(settings);
            _nextSnapshots.Clear();
            _snapshotClock = 0;
            RebuildPlayers();
        }

        // The joined players are told why (reason); by default, that the lobby or the game closed.
        public void Stop(NetDisconnectReason? why = null)
        {
            // A stop from inside PlayerLeft goes on with the first one's reason.
            var reason = _stopReason ?? why ?? (IsInLobby ? NetDisconnectReason.LobbyClosed : NetDisconnectReason.HostClosed);
            _stopReason = reason;
            var session = _session;

            // Each is taken out before the game hears of it, so a stop from inside PlayerLeft goes on with the others.
            while (_peers.Count > 0)
            {
                var peer = _peers[0];
                _peers.RemoveAt(0);
                peer.link.Close(peer.player != null ? reason : NetDisconnectReason.Unknown);
                if (peer.player != null)
                {
                    PlayerLeft?.Invoke(peer.player.id, ConnectedPlayerCount);
                    if (_session != session)
                    {
                        return;
                    }
                }
            }

            _session++;
            _stopReason = null;
            _received = false;
            _playersChanged = false;
            _listener?.Stop();
            _listener = null;
            _players.Clear();
            IsInLobby = false;
            _writeLobby = null;
            _lobbyState = null;
        }

        // The answer to a player's command. It goes out after this frame's update, and makes that
        // update go to the player now instead of at its interval. Called from inside ReplySent, it waits for the
        // next frame's update. Dropped for a player without the world: they can't have sent a command.
        public void Reply(int playerId, uint request, byte[] reply)
        {
            var peer = FindPeer(playerId);
            if (peer != null && peer.hasWorld)
            {
                peer.replies.Add(new ReplyMessage { request = request, bytes = reply });
            }
        }

        // What the game does with a command sent as this type (ClientSession.Send<T>). When it returns, the player
        // gets a reply with nothing in it. One handler per type: a later one takes the first one's place. Give
        // them before players join: a command of a type without a handler closes the player's link, and so does
        // a handler that throws.
        public void OnCommand<T>(Action<int, T> handler)
        {
            _commands[TypeName<T>.value] = (playerId, bytes) =>
            {
                handler(playerId, _clientCodec.Read<T>(bytes));
                return Array.Empty<byte>();
            };
        }

        // The same, and the reply is what the handler returns: it goes to whoever sent the command
        // (ClientSession.Send<T, TReply>).
        public void OnCommand<T, TReply>(Func<int, T, TReply> handler)
        {
            _commands[TypeName<T>.value] = (playerId, bytes) => _codec.Write(handler(playerId, _clientCodec.Read<T>(bytes)));
        }

        // What the game does with a message sent as this type (ClientSession.SendMessage<T>). As with commands,
        // a message of a type without a handler closes the player's link.
        public void OnMessage<T>(Action<int, T> handler)
        {
            _messages[TypeName<T>.value] = (playerId, bytes) => handler(playerId, _clientCodec.Read<T>(bytes));
        }

        // The game's own message to one joined player.
        public void Send(int playerId, byte[] message)
        {
            var peer = FindPeer(playerId);
            if (peer != null && peer.IsJoined)
            {
                Send(peer, _frames.Wrap(NetMessageKind.Message, message));
            }
        }

        // The same, as one of the game's types: it goes to the handler the player's game gave for the type
        // (ClientSession.OnMessage<T>).
        public void Send<T>(int playerId, T message)
        {
            var peer = FindPeer(playerId);
            if (peer != null && peer.IsJoined)
            {
                Send(peer, EncodeTyped(message));
            }
        }

        // The game's own message to every joined player. Check ClientCount before writing one nobody gets.
        public void SendAll(byte[] message)
        {
            SendToJoined(() => _frames.Wrap(NetMessageKind.Message, message));
        }

        // The same, as one of the game's types. Written only when someone gets it.
        public void SendAll<T>(T message)
        {
            SendToJoined(() => EncodeTyped(message));
        }

        // Puts what was sent since Update on the wire now.
        public void Flush()
        {
            if (_needsFlush && _listener != null)
            {
                _needsFlush = false;
                _listener.Flush();
            }
        }

        public void Kick(int playerId)
        {
            FindPeer(playerId)?.link.Close(NetDisconnectReason.Kicked);
        }

        // The game replaced its world (it loaded another): the players who have the old one are sent away
        // with NetDisconnectReason.OutOfSync, to join again. Those still waiting get the new one.
        public void Resync()
        {
            foreach (var peer in _peers)
            {
                if (peer.hasWorld)
                {
                    peer.link.Close(NetDisconnectReason.OutOfSync);
                }
            }
        }

        // A joined player, or null.
        public NetPlayer FindPlayer(int playerId)
        {
            return _players.Find(player => player.id == playerId);
        }

        // The joined player's network address, or null.
        public string AddressOf(int playerId)
        {
            return FindPeer(playerId)?.link.Address;
        }

        // Kicks the player and everyone else at their address, and keeps the address out.
        public void Ban(int playerId)
        {
            var peer = FindPeer(playerId);
            if (peer == null)
            {
                return;
            }

            var address = peer.AddressKey;
            try
            {
                _settings.bans?.Ban(address);
            }
            finally
            {
                // Also when the ban could not be kept: they leave now all the same.
                foreach (var other in _peers)
                {
                    if (other.AddressKey == address)
                    {
                        other.link.Close(NetDisconnectReason.Banned);
                    }
                }
            }
        }

        // Reads the network and hands the game what players sent. Once per frame: it also refills each
        // peer's budget, so the seconds are real ones, also after a long frame.
        public void Receive(float deltaSeconds)
        {
            if (_listener == null)
            {
                return;
            }

            _received = true;
            _listener.Poll();
            while (_listener.TryAccept(out var link))
            {
                AddPeer(link);
            }

            var session = _session;
            foreach (var peer in _peers)
            {
                peer.budget.Refill(deltaSeconds);
                ReceiveFrom(peer);
                if (_session != session)
                {
                    return;
                }
            }
        }

        public void Update(float deltaSeconds)
        {
            if (_listener == null)
            {
                return;
            }

            var session = _session;
            if (!_received)
            {
                Receive(deltaSeconds);
                if (_session != session)
                {
                    return;
                }
            }

            _received = false;
            _roundSent = false;

            _passwords.Update(deltaSeconds);
            CloseOverdue(deltaSeconds);
            UpdateSnapshotUploads(deltaSeconds);
            if (_session != session)
            {
                return;
            }

            RemoveDropped();
            if (_session != session)
            {
                return;
            }

            SendUpdatesWhenDue(deltaSeconds);
            if (_session != session)
            {
                return;
            }

            if (_playersChanged)
            {
                _playersChanged = false;
                BroadcastPlayers();
                PlayersChanged?.Invoke();
            }

            Flush();
        }

        // After Listen: players who join wait without the world until StartGame.
        public void OpenLobby()
        {
            IsInLobby = true;
        }

        // The game's own bytes for its lobby screen. Sent to lobby players now and on joining.
        public void SetLobbyState(Func<byte[]> write)
        {
            _writeLobby = write;
            _lobbyState = null;
            if (IsInLobby)
            {
                SendToJoined(EncodeLobby);
            }
        }

        // Once the world is ready, Update gives lobby players the available upload slots.
        public void StartGame()
        {
            IsInLobby = false;
        }

        // The server promoted this player. Their game makes a key pair to log in with next time, sends the public
        // key (INetAdmin.KeyGiven), and keeps the private one once it hears that the public one was stored.
        public void GrantAdmin(int playerId)
        {
            var peer = FindPeer(playerId);
            if (peer == null)
            {
                return;
            }

            // Without an INetAdmin no key can log in.
            peer.isKeyAsked = _settings.admin != null;
            SetAdmin(peer, true, keyAsk: peer.isKeyAsked ? ++peer.keyAsk : 0);
        }

        public void RevokeAdmin(int playerId)
        {
            var peer = FindPeer(playerId);
            if (peer == null)
            {
                return;
            }

            peer.adminKey = null;
            peer.isKeyAsked = false;
            SetAdmin(peer, false);
        }

        // The public key this player logged in with, or gave after GrantAdmin: a moment after it, so until then it is
        // the one from before. Null when they are no admin, are one by the password alone, or aren't here.
        public byte[]? AdminKeyOf(int playerId)
        {
            return FindPeer(playerId)?.adminKey;
        }

        private void AddPeer(ITransport link)
        {
            var pending = _peers.Count(peer => peer.player == null);
            var address = NetAddress.KeyOf(link.Address);
            var pendingHere = _peers.Count(peer => peer.player == null && peer.AddressKey == address);
            if (pending >= _limits.maxPendingPeers || pendingHere >= _limits.maxPendingPerAddress)
            {
                link.Close();
                return;
            }

            var added = new HostPeer(link, _limits);
            _peers.Add(added);
            SendChallenge(added, NetMessageKind.Challenge);
        }

        // Stops at a closed link: what a player sent just before they left is dropped.
        private void ReceiveFrom(HostPeer peer)
        {
            while (peer.link.IsConnected && peer.link.TryReceive(out var frame))
            {
                Handle(peer, frame);
            }
        }

        // Whatever a client sends, a bad frame closes its link instead of throwing out of Receive.
        private void Handle(HostPeer peer, byte[] frame)
        {
            if (frame.Length > _limits.maxClientMessageBytes)
            {
                CloseBadPeer(peer, $"a frame of {frame.Length} bytes is over the limit");
                return;
            }

            if (!peer.budget.TrySpend(frame.Length))
            {
                CloseBadPeer(peer, "it sent more than a client may");
                return;
            }

            // A refused peer's frames are drained, so it can't keep guessing on one link.
            if (peer.isRefused)
            {
                return;
            }

            try
            {
                HandleFrame(peer, frame);
            }
            catch (Exception e)
            {
                // The message can repeat what the client sent.
                CloseBadPeer(peer, CleanForLog(e.Message));
            }
        }

        private void HandleFrame(HostPeer peer, byte[] frame)
        {
            var kind = _frames.KindOf(frame);
            if (peer.player == null)
            {
                if (kind == NetMessageKind.Hello && _frames.DecodePlain<HelloMessage>(frame) is { } hello)
                {
                    Greet(peer, hello);
                }

                return;
            }

            switch (kind)
            {
                case NetMessageKind.SnapshotProgress:
                    ReadSnapshotProgress(peer, frame);
                    break;
                case NetMessageKind.Command:
                    HandleCommand(peer, frame);
                    break;
                case NetMessageKind.Message:
                    if (peer.hasWorld)
                    {
                        _game.OnMessage(peer.player.id, _frames.BodyOf(frame));
                    }

                    break;
                case NetMessageKind.Typed:
                    if (peer.hasWorld)
                    {
                        HandleTyped(peer, frame);
                    }

                    break;
                case NetMessageKind.AdminChallengeRequest:
                    SendChallenge(peer, NetMessageKind.AdminChallenge);
                    break;
                case NetMessageKind.AdminLogin:
                    HandleAdminLogin(peer, frame);
                    break;
                case NetMessageKind.AdminKey:
                    HandleAdminKey(peer, frame);
                    break;
                case NetMessageKind.AdminCommand:
                    HandleAdminCommand(peer, frame);
                    break;
            }
        }

        // keyAsk: 0 asks for no key.
        private void SetAdmin(HostPeer peer, bool isAdmin, bool isLoginAnswer = false, int keyAsk = 0)
        {
            // Only a real change: any player can send logins that fail, and each change goes to everyone.
            _playersChanged |= peer.player.isAdmin != isAdmin;
            peer.player.isAdmin = isAdmin;
            Send(peer, _frames.Encode(NetMessageKind.AdminState, new AdminStateMessage { isAdmin = isAdmin, isLoginAnswer = isLoginAnswer, keyAsk = keyAsk }));
        }

        private void SendChallenge(HostPeer peer, NetMessageKind kind)
        {
            peer.nonce = _passwords.NewNonce();
            Send(peer, _frames.Encode(kind, new ChallengeMessage { nonce = peer.nonce, salt = _passwords.Salt }));
        }

        // A wrong password starts a cooldown as long as a wrong join password's, so guessing is just as slow.
        private void HandleAdminLogin(HostPeer peer, byte[] frame)
        {
            var login = _frames.DecodePlain<AdminLoginMessage>(frame);
            var nonce = peer.nonce;
            peer.nonce = null;

            var address = peer.AddressKey;
            var binding = peer.link.ChannelBinding;
            var canCheck = _settings.admin != null && nonce != null && login?.proof != null;
            var isRight = false;
            if (canCheck && login.isKey)
            {
                // A key can't be guessed, so a wrong one (the server no longer takes it) costs nothing.
                isRight = _passwords.IsAdminKey(login.publicKey, login.proof, nonce, binding);
                peer.adminKey = isRight ? login.publicKey : peer.adminKey;
            }
            else if (canCheck && !_passwords.IsCoolingDown(address, isAdmin: true))
            {
                isRight = _passwords.IsAdminPassword(login.proof, nonce, binding);
                if (!isRight)
                {
                    _passwords.StartCooldown(address, isAdmin: true);
                    Log(LogLevel.Warn, $"Wrong admin password from {peer.link.Address}");
                }
            }

            if (isRight)
            {
                Log(LogLevel.Info, $"{peer.player.name} is admin");
            }

            // A login that failed or couldn't be checked never demotes: the player keeps what they had.
            SetAdmin(peer, isRight || peer.player.isAdmin, isLoginAnswer: true);
        }

        // Once for each promotion, and only for the last one: that key is the one the player's game waits to keep. It
        // keeps an older one until it hears that this one was stored.
        private void HandleAdminKey(HostPeer peer, byte[] frame)
        {
            var message = _frames.DecodePlain<AdminKeyMessage>(frame);
            if (!peer.isKeyAsked || message?.ask != peer.keyAsk)
            {
                return;
            }

            peer.isKeyAsked = false;
            var key = message.publicKey;
            var isStored = false;
            if (_passwords.IsNewAdminKey(key))
            {
                // The admin can revoke from inside.
                isStored = _settings.admin.KeyGiven(peer.player.id, key) && peer.player.isAdmin;
                peer.adminKey = isStored ? key : peer.adminKey;
            }
            else
            {
                Log(LogLevel.Warn, $"{peer.player.name} sent no usable admin key");
            }

            Send(peer, _frames.Encode(NetMessageKind.AdminKeyAnswer, new AdminKeyAnswerMessage { ask = message.ask, isStored = isStored }));
        }

        private void HandleAdminCommand(HostPeer peer, byte[] frame)
        {
            var message = _frames.DecodePlain<AdminCommandMessage>(frame);
            NetAdminReply reply;
            if (!peer.player.isAdmin || _settings.admin == null)
            {
                reply = new NetAdminReply { ok = false, message = "Only an admin can do that." };
            }
            else if (message?.command == null)
            {
                reply = new NetAdminReply { ok = false, message = "The command was not understood." };
            }
            else
            {
                Log(LogLevel.Info, $"Admin {peer.player.name}: {CleanForLog(message.command)} {CleanForLog(message.argument)}");
                reply = _settings.admin.Run(peer.player.id, message.command, message.argument);
            }

            Send(peer, _frames.Encode(NetMessageKind.AdminReply, new AdminReplyMessage { ok = reply.ok, message = reply.message }));
        }

        // Everything sent goes through here, so the end of the frame puts it on the wire.
        private void Send(HostPeer peer, byte[] frame)
        {
            peer.link.Send(frame);
            _needsFlush = true;
        }

        // A command without bytes still reaches the game, so the player gets an answer. A client sends none, and no
        // messages, before it has the world: in a lobby there may be none for the game to change.
        private void HandleCommand(HostPeer peer, byte[] frame)
        {
            if (!peer.hasWorld)
            {
                return;
            }

            var message = _frames.DecodePlain<CommandMessage>(frame);
            if (message == null)
            {
                return;
            }

            var bytes = message.bytes ?? Array.Empty<byte>();
            if (message.type == null)
            {
                _game.OnCommand(peer.player.id, message.request, bytes);
            }
            else if (_commands.TryGetValue(message.type, out var handler))
            {
                peer.replies.Add(new ReplyMessage { request = message.request, bytes = handler(peer.player.id, bytes) });
            }
            else
            {
                CloseBadPeer(peer, $"it sent a command '{CleanForLog(message.type)}' that the game has no handler for");
            }
        }

        private void HandleTyped(HostPeer peer, byte[] frame)
        {
            var message = _frames.DecodePlain<TypedMessage>(frame);
            if (message?.type != null && _messages.TryGetValue(message.type, out var handler))
            {
                handler(peer.player.id, message.bytes ?? Array.Empty<byte>());
            }
            else
            {
                CloseBadPeer(peer, $"it sent a message '{CleanForLog(message?.type)}' that the game has no handler for");
            }
        }

        private byte[] EncodeTyped<T>(T message)
        {
            return _frames.Encode(NetMessageKind.Typed, new TypedMessage { type = TypeName<T>.value, bytes = _codec.Write(message) });
        }

        private void CloseBadPeer(HostPeer peer, string reason)
        {
            Log(LogLevel.Warn, $"Closed a peer at {peer.link.Address}: {reason}");
            peer.link.Close();
        }

        private void Greet(HostPeer peer, HelloMessage hello)
        {
            var session = _session;
            var refusal = Check(peer, hello);
            if (_session != session)
            {
                return;
            }

            if (refusal != NetRefusal.None)
            {
                if (refusal == NetRefusal.WrongPassword)
                {
                    _passwords.StartCooldown(peer.AddressKey, isAdmin: false);
                }

                Send(peer, _frames.Encode(NetMessageKind.Refused, new RefusedMessage { reason = (int)refusal, version = _game.Version }));
                peer.isRefused = true;
                peer.closeIn = _limits.refusedGraceSeconds;
                peer.isCloseInNew = true;
                return;
            }

            peer.player = new NetPlayer
            {
                id = _nextPlayerId++,
                name = SanitiseName(hello.name),
                color = SanitiseColor(hello.color),
            };
            peer.nonce = null;
            _playersChanged = true;
            RebuildPlayers();

            Send(peer, _frames.Encode(NetMessageKind.Welcome, new WelcomeMessage
            {
                playerId = peer.player.id,
                players = _players,
                inLobby = IsInLobby,
                hasAdmin = _passwords.HasAdminLogin,
            }));

            if (IsInLobby)
            {
                Send(peer, EncodeLobby());
                if (_session != session)
                {
                    return;
                }
            }

            PlayerJoined?.Invoke(peer.player);
        }

        private void UpdateSnapshotUploads(float deltaSeconds)
        {
            ForgetOldSnapshots(deltaSeconds);
            if (IsInLobby)
            {
                return;
            }

            var session = _session;
            var active = CountUploads(deltaSeconds);
            var slots = Math.Max(1, _settings.maxWorldUploads);
            foreach (var peer in _peers)
            {
                if (!peer.IsJoined || peer.hasWorld)
                {
                    continue;
                }

                if (active >= slots || _nextSnapshots.ContainsKey(peer.AddressKey))
                {
                    TellQueued(peer, deltaSeconds);
                    continue;
                }

                // The others get their updates first, so the world this player gets is where their
                // stream stands: a game that sends every player the same updates needs that.
                if (!_roundSent)
                {
                    SendUpdates(true);
                    if (_session != session)
                    {
                        return;
                    }
                }

                StartSnapshotInterval(peer);
                var isSent = TrySendWorld(peer);
                if (_session != session)
                {
                    return;
                }

                if (isSent)
                {
                    active++;
                }
            }
        }

        private void ForgetOldSnapshots(float deltaSeconds)
        {
            _snapshotClock += deltaSeconds;
            foreach (var (address, endsAt) in _nextSnapshots)
            {
                if (_snapshotClock >= endsAt)
                {
                    // A dictionary allows this while it is read.
                    _nextSnapshots.Remove(address);
                }
            }
        }

        private void StartSnapshotInterval(HostPeer peer)
        {
            if (_limits.snapshotAddressIntervalSeconds > 0f && !IsLocal(peer.link.Address))
            {
                _nextSnapshots[peer.AddressKey] = _snapshotClock + _limits.snapshotAddressIntervalSeconds;
            }
        }

        // On this machine, or a link that doesn't know its address.
        private static bool IsLocal(string address)
        {
            return string.IsNullOrWhiteSpace(address) || address == LoopbackTransport.DefaultAddress
                || (IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip));
        }

        // The uploads still going on. One that stopped moving, or is far too slow, is closed.
        private int CountUploads(float deltaSeconds)
        {
            var active = 0;
            foreach (var peer in _peers)
            {
                if (!peer.link.IsConnected || !peer.IsUploading)
                {
                    continue;
                }

                // Progress read in this frame ends the silence, however long the frame was.
                peer.snapshotIdleSeconds = peer.hasNewProgress ? 0f : peer.snapshotIdleSeconds + deltaSeconds;
                peer.hasNewProgress = false;
                peer.snapshotSeconds += deltaSeconds;
                if (peer.snapshotIdleSeconds >= _limits.snapshotIdleTimeoutSeconds || IsTooSlow(peer))
                {
                    peer.link.Close();
                    continue;
                }

                active++;
            }

            return active;
        }

        private bool IsTooSlow(HostPeer peer)
        {
            var secondsBehind = peer.snapshotSeconds - (float)peer.snapshotReceived / _limits.minSnapshotBytesPerSecond;
            return _limits.minSnapshotBytesPerSecond > 0 && secondsBehind >= _limits.snapshotIdleTimeoutSeconds;
        }

        private void TellQueued(HostPeer peer, float deltaSeconds)
        {
            peer.snapshotNoticeIn -= deltaSeconds;
            if (peer.snapshotNoticeIn <= 0f)
            {
                Send(peer, SnapshotQueuedFrame);
                peer.snapshotNoticeIn = _limits.snapshotQueueNoticeSeconds;
            }
        }

        private void ReadSnapshotProgress(HostPeer peer, byte[] frame)
        {
            if (!peer.IsUploading)
            {
                return;
            }

            var received = _frames.DecodePlain<int>(frame);
            if (received > peer.snapshotReceived && received <= peer.snapshotBytes)
            {
                peer.snapshotReceived = received;
                peer.hasNewProgress = true;
            }
        }

        private bool TrySendWorld(HostPeer peer)
        {
            try
            {
                // Set first: a world that could not be written is not tried again.
                peer.hasWorld = true;
                var session = _session;
                var snapshot = _game.WriteSnapshot(peer.player.id);
                if (_session != session)
                {
                    return false;
                }

                peer.snapshotBytes = snapshot.Length;
                foreach (var part in PartAssembly.Split(snapshot, _limits.snapshotPartBytes))
                {
                    Send(peer, _frames.Encode(NetMessageKind.SnapshotPart, part));
                }

                WorldSent?.Invoke(peer.player.id);
                return peer.link.IsConnected;
            }
            catch (Exception e)
            {
                Log(LogLevel.Error, $"Could not send the join snapshot: {e}");
                peer.link.Close();
                return false;
            }
        }

        private NetRefusal Check(HostPeer peer, HelloMessage hello)
        {
            var address = peer.AddressKey;
            if (_settings.bans != null && _settings.bans.IsBanned(address))
            {
                return NetRefusal.Banned;
            }

            // Cooling down: refused without reading the password.
            if (_passwords.IsCoolingDown(address, isAdmin: false))
            {
                return NetRefusal.WrongPassword;
            }

            var isOtherGame = hello.protocol != NetProtocol.Version || !IsSame(hello.fingerprint, _game.Fingerprint());
            if (isOtherGame)
            {
                return NetRefusal.VersionMismatch;
            }

            // The proof answers this peer's own nonce on its own link, so one from another link fails.
            if (!_passwords.CanJoin(hello.proof, peer.nonce, peer.link.ChannelBinding))
            {
                return NetRefusal.WrongPassword;
            }

            if (_players.Count >= _settings.maxPlayers)
            {
                return NetRefusal.Full;
            }

            return NetRefusal.None;
        }

        private static bool IsSame(byte[] theirs, byte[] ours)
        {
            return theirs != null && theirs.AsSpan().SequenceEqual(ours);
        }

        private string SanitiseName(string name)
        {
            if (name == null)
            {
                return "";
            }

            var cleaned = WithoutControls(name).Replace("<", "").Replace(">", "").Trim();

            // Trimmed again: the cut can fall right after a space.
            return cleaned.Length > _limits.maxNameLength ? cleaned.Substring(0, _limits.maxNameLength).TrimEnd() : cleaned;
        }

        // A line break or an escape code in a client's text could forge a log line or steer the server's console,
        // and a format character could turn the text around it.
        private static string WithoutControls(string text)
        {
            var kept = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
            {
                var isDropped = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
                if (!isDropped)
                {
                    kept.Append(rune.ToString());
                }
            }

            return kept.ToString();
        }

        // Cut first: the text can be as long as a frame.
        private static string CleanForLog(string text)
        {
            return text == null ? "" : WithoutControls(text.Length > MaxLoggedLength ? text.Substring(0, MaxLoggedLength) : text);
        }

        // '#' then 6 or 8 hex digits, or none.
        private static string SanitiseColor(string color)
        {
            var isHex = color?.Length is 7 or 9 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
            return isHex ? color : "";
        }

        // Every send interval, and right away to a peer with replies waiting, so a
        // command's effect and its reply don't wait for the timer.
        private void SendUpdatesWhenDue(float deltaSeconds)
        {
            _sendTimer += deltaSeconds;
            var due = _sendTimer >= sendInterval;
            if (due)
            {
                // Keeps the remainder so frames that don't divide the interval still average it;
                // one interval at most, so a stall doesn't become a burst.
                _sendTimer = Math.Min(_sendTimer - sendInterval, sendInterval);
            }

            SendUpdates(due && !_roundSent);
        }

        // A round: every player with the world gets what changed. Not a round: only those with replies waiting.
        private void SendUpdates(bool round)
        {
            _roundSent |= round;
            var session = _session;
            foreach (var peer in _peers)
            {
                var ready = peer.hasWorld && peer.link.IsConnected;
                if (ready && (round || peer.replies.Count > 0))
                {
                    TrySendUpdate(peer);
                    if (_session != session)
                    {
                        return;
                    }
                }
            }
        }

        // A game that fails on one player's update costs that player, not the others theirs.
        private void TrySendUpdate(HostPeer peer)
        {
            try
            {
                SendUpdate(peer);
            }
            catch (Exception e)
            {
                Log(LogLevel.Error, $"Could not send an update: {e}");
                peer.link.Close();
            }
        }

        // Something goes out even when nothing changed, so the client can tell a quiet host from a lost one.
        private void SendUpdate(HostPeer peer)
        {
            var session = _session;
            var update = _game.WriteUpdate(peer.player.id);
            if (_session != session)
            {
                return;
            }

            Send(peer, update != null ? _frames.Wrap(NetMessageKind.Update, update) : IdleFrame);

            // Each is taken out before the game hears of it. One added from inside ReplySent stays for the next
            // update: this one was written before it.
            for (var left = peer.replies.Count; left > 0; left--)
            {
                var reply = peer.replies[0];
                peer.replies.RemoveAt(0);
                Send(peer, _frames.Encode(NetMessageKind.Reply, reply));
                ReplySent?.Invoke(peer.player.id, reply.request);
                if (_session != session)
                {
                    return;
                }
            }

            UpdatesSent++;
        }

        // Peers that said no hello in time, and refused ones that had time to read why.
        private void CloseOverdue(float deltaSeconds)
        {
            foreach (var peer in _peers)
            {
                if (peer.player != null)
                {
                    continue;
                }

                // The frame that took or refused the peer can be a long one, all of it from before.
                if (!peer.isCloseInNew)
                {
                    peer.closeIn -= deltaSeconds;
                }

                peer.isCloseInNew = false;
                if (peer.closeIn <= 0f)
                {
                    peer.link.Close();
                }
            }
        }

        private void RemoveDropped()
        {
            var session = _session;
            var joinedPeerLeft = false;
            try
            {
                for (var i = _peers.Count - 1; i >= 0; i--)
                {
                    var peer = _peers[i];
                    if (peer.link.IsConnected)
                    {
                        continue;
                    }

                    peer.link.Close();
                    _peers.RemoveAt(i);
                    if (peer.player != null)
                    {
                        joinedPeerLeft = true;

                        // Only a reason the player gave: none comes with an ordinary leave, or when the host closed the link.
                        var reason = peer.link.RemoteCloseReason;
                        if (reason != NetDisconnectReason.Unknown)
                        {
                            Log(LogLevel.Info, $"{peer.player.name} left: {reason}");
                        }

                        PlayerLeft?.Invoke(peer.player.id, ConnectedPlayerCount);
                        if (_session != session)
                        {
                            return;
                        }
                    }
                }
            }
            finally
            {
                // Also when PlayerLeft throws: the player is gone all the same.
                if (joinedPeerLeft && _session == session)
                {
                    _playersChanged = true;
                    RebuildPlayers();
                }
            }
        }

        private void BroadcastPlayers()
        {
            SendToJoined(() => _frames.Encode(NetMessageKind.Players, new PlayersMessage { players = _players }));
        }

        private byte[] EncodeLobby()
        {
            var state = _lobbyState;
            if (state == null)
            {
                var session = _session;
                state = _writeLobby?.Invoke() ?? Array.Empty<byte>();

                // Not kept when the game stopped the session while writing: the next one has a lobby of its own.
                if (_session == session)
                {
                    _lobbyState = state;
                }
            }

            return _frames.Encode(NetMessageKind.Lobby, new LobbyMessage { state = state });
        }

        // Encodes only when someone has joined: a host alone sends nothing, and the first encode of a kind is slow.
        // Before the loop: writing the lobby calls the game.
        private void SendToJoined(Func<byte[]> encode)
        {
            if (ClientCount == 0)
            {
                return;
            }

            var message = encode();
            foreach (var peer in _peers)
            {
                if (peer.IsJoined)
                {
                    Send(peer, message);
                }
            }
        }

        // A player whose link closed stays until RemoveDropped takes them out, so PlayerLeft can still look them up.
        private void RebuildPlayers()
        {
            _players.Clear();
            if (_settings.hasHostPlayer)
            {
                _players.Add(_hostPlayer);
            }
            foreach (var peer in _peers)
            {
                if (peer.player != null)
                {
                    _players.Add(peer.player);
                }
            }
        }

        private HostPeer FindPeer(int playerId)
        {
            return _peers.Find(peer => peer.player?.id == playerId);
        }

        private void Log(LogLevel level, string message)
        {
            _logger?.Log(level, message);
        }
    }
}
