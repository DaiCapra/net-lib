using System;
using System.Collections.Generic;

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

        // Players who know it run admin commands through admin. Empty, or no admin: no login.
        public string adminPassword = "";
        public INetAdmin admin;

        // Addresses refused at hello. Null bans nobody.
        public INetBans bans;
    }

    public enum NetLogLevel
    {
        Info,
        Warn,
        Error,
    }

    // The host's side of a session, with no game in it: the world, its updates and what players ask for pass
    // as the game's bytes (INetHostGame). Call Receive before the game's tick, so commands that arrived run in
    // the same frame, and Update after it, paused or not (Update receives too when Receive wasn't called).
    // A client says Hello, gets Welcome and the world, then updates. In a lobby (OpenLobby) the world waits
    // for StartGame, so players can gather before it exists. A command's reply goes out after the update of
    // the same frame.
    public class HostSession
    {
        // Updates go out 20 times a second. Counts of updates that stand for a time use SendsPerSecond.
        public const float SendIntervalSeconds = 0.05f;
        public const int SendsPerSecond = 20;

        private const int SnapshotPartBytes = 64 * 1024;
        private const float SnapshotQueueNoticeSeconds = 5f;
        private const float SnapshotIdleTimeoutSeconds = 45f;
        private static readonly byte[] SnapshotQueuedFrame = { (byte)NetMessageKind.SnapshotQueued };
        private static readonly byte[] IdleFrame = { (byte)NetMessageKind.Idle };

        // A refused client gets this long to read why before the host closes the link.
        // Closing at once can drop the reason on a real network.
        private const float RefusedGraceSeconds = 2f;

        // A peer that has not joined in this long is closed.
        private const float HelloDeadlineSeconds = 10f;

        // More peers waiting to join than this, and new links are closed at accept.
        private const int MaxPendingPeers = 8;

        // One address can't take every waiting slot and keep the others out.
        private const int MaxPendingPerAddress = 3;

        // After a wrong password, the address is refused without a password check for this long.
        private const float WrongPasswordCooldownSeconds = 3f;

        private const int MaxNameLength = 24;

        // Seconds between updates. 0 sends every frame.
        public float sendInterval = SendIntervalSeconds;

        private readonly INetHostGame _game;
        private readonly NetFrames _frames = new();
        private readonly List<Peer> _peers = new();
        private readonly List<NetPlayer> _players = new();
        private readonly Dictionary<string, float> _passwordCooldowns = new();
        private readonly List<string> _cooldownAddresses = new();
        private readonly List<string> _expiredAddresses = new();
        private readonly PasswordProof _passwordProof = new();

        // This session's salt, and the key made from the password. No key: no password.
        private byte[] _passwordSalt;
        private byte[] _passwordKey;
        private byte[] _adminKey;
        private INetListener _listener;
        private NetHostSettings _settings;
        private NetPlayer _hostPlayer;
        private int _nextPlayerId = 1;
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

        public HostSession(INetHostGame game)
        {
            _game = game;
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

        public event Action<NetLogLevel, string> Logged;

        public bool IsListening => _listener != null;

        // Players are gathering; the game hasn't started (OpenLobby until StartGame).
        public bool IsInLobby { get; private set; }

        public int UpdatesSent { get; private set; }

        // The host first, then every joined client.
        public IReadOnlyList<NetPlayer> Players => _players;

        // Unlike Players, this reflects disconnects even during PlayerLeft,
        // before the published player list is rebuilt.
        public int ConnectedPlayerCount
        {
            get
            {
                var count = _listener != null && _settings.hasHostPlayer ? 1 : 0;
                return count + ClientCount;
            }
        }

        // Joined players on a link, so not the host's own.
        public int ClientCount
        {
            get
            {
                var count = 0;
                foreach (var peer in _peers)
                {
                    if (IsJoined(peer))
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
            _listener = listener;
            _settings = settings;
            _hostPlayer = new NetPlayer { id = 0, name = settings.hostName, color = settings.hostColor, isHost = true };
            _nextPlayerId = 1;
            _sendTimer = 0f;
            _passwordSalt = _passwordProof.NewRandom();
            var hasPassword = !string.IsNullOrEmpty(settings.password);
            _passwordKey = hasPassword ? _passwordProof.KeyOf(settings.password, _passwordSalt) : null;
            var hasAdmin = settings.admin != null && !string.IsNullOrEmpty(settings.adminPassword);
            _adminKey = hasAdmin ? _passwordProof.AdminKeyOf(settings.adminPassword, _passwordSalt) : null;
            RebuildPlayers();
        }

        // The joined players are told why (reason); by default, that the lobby or the game closed.
        public void Stop(NetDisconnectReason? why = null)
        {
            var reason = why ?? (IsInLobby ? NetDisconnectReason.LobbyClosed : NetDisconnectReason.HostClosed);
            foreach (var peer in _peers)
            {
                peer.link.Close(peer.player != null ? reason : NetDisconnectReason.Unknown);
                if (peer.player != null)
                {
                    PlayerLeft?.Invoke(peer.player.id, ConnectedPlayerCount);
                }
            }

            _peers.Clear();
            _passwordCooldowns.Clear();
            _passwordKey = null;
            _adminKey = null;
            _passwordSalt = null;
            _listener?.Stop();
            _listener = null;
            _players.Clear();
            IsInLobby = false;
            _writeLobby = null;
            _lobbyState = null;
        }

        // The answer to a player's command. It goes out after this frame's update, and makes that
        // update go to the player now instead of at its interval.
        public void Reply(int playerId, uint request, byte[] reply)
        {
            FindPeer(playerId)?.replies.Add(new ReplyMessage { request = request, bytes = reply });
        }

        // The game's own message to one joined player.
        public void Send(int playerId, byte[] message)
        {
            var peer = FindPeer(playerId);
            if (peer != null && IsJoined(peer))
            {
                Send(peer, _frames.Wrap(NetMessageKind.Message, message));
            }
        }

        // The game's own message to every joined player. Check ClientCount before writing one nobody gets.
        public void SendAll(byte[] message)
        {
            SendToJoined(() => _frames.Wrap(NetMessageKind.Message, message));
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
            var peer = FindPeer(playerId);
            if (peer != null)
            {
                peer.link.Close(NetDisconnectReason.Kicked);
            }
        }

        // A joined player, or null.
        public NetPlayer FindPlayer(int playerId)
        {
            foreach (var player in _players)
            {
                if (player.id == playerId)
                {
                    return player;
                }
            }

            return null;
        }

        // The joined player's network address, or null.
        public string AddressOf(int playerId)
        {
            return FindPeer(playerId)?.link.Address;
        }

        // Kicks the player and keeps their address out.
        public void Ban(int playerId)
        {
            var peer = FindPeer(playerId);
            if (peer == null)
            {
                return;
            }

            _settings.bans?.Ban(peer.link.Address);
            peer.link.Close(NetDisconnectReason.Banned);
        }

        // Reads the network and hands the game what players sent. Once per frame: it also refills each
        // peer's budget.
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

            foreach (var peer in _peers)
            {
                peer.budget.Refill(deltaSeconds);
                ReceiveFrom(peer);
            }
        }

        public void Update(float deltaSeconds)
        {
            if (_listener == null)
            {
                return;
            }

            if (!_received)
            {
                Receive(deltaSeconds);
            }

            _received = false;
            _roundSent = false;

            CountDownPasswordCooldowns(deltaSeconds);
            CloseRefused(deltaSeconds);
            CloseOverdueHellos(deltaSeconds);
            UpdateSnapshotUploads(deltaSeconds);
            RemoveDropped();
            SendUpdatesWhenDue(deltaSeconds);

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

        // The server promoted this player. The key goes to them to log in with next time.
        public void GrantAdmin(int playerId, byte[] key)
        {
            SetAdmin(FindPeer(playerId), true, key);
        }

        public void RevokeAdmin(int playerId)
        {
            SetAdmin(FindPeer(playerId), false, null);
        }

        private void AddPeer(ITransport link)
        {
            var hasRoom = CountPending(null) < MaxPendingPeers && CountPending(link.Address) < MaxPendingPerAddress;
            if (!hasRoom)
            {
                link.Close();
                return;
            }

            var peer = new Peer { link = link, nonce = _passwordProof.NewRandom() };
            _peers.Add(peer);
            Send(peer, _frames.Encode(NetMessageKind.Challenge, new ChallengeMessage { nonce = peer.nonce, salt = _passwordSalt }));
        }

        // Peers that have not joined yet. address null counts them all.
        private int CountPending(string address)
        {
            var count = 0;
            foreach (var peer in _peers)
            {
                var isCounted = address == null || peer.link.Address == address;
                if (peer.player == null && isCounted)
                {
                    count++;
                }
            }

            return count;
        }

        private void ReceiveFrom(Peer peer)
        {
            while (peer.link.IsConnected && peer.link.TryReceive(out var frame))
            {
                if (!TryHandle(peer, frame))
                {
                    return;
                }
            }
        }

        // False when the peer was closed and must not be read again.
        private bool TryHandle(Peer peer, byte[] frame)
        {
            if (frame.Length > NetProtocol.MaxClientMessageBytes)
            {
                CloseBadPeer(peer, $"a frame of {frame.Length} bytes is over the limit");
                return false;
            }

            if (!peer.budget.TrySpend(frame.Length))
            {
                CloseBadPeer(peer, "it sent more than a client may");
                return false;
            }

            // A refused peer's frames are drained, so it can't keep guessing on one link.
            if (peer.refusedFor > 0f)
            {
                return true;
            }

            try
            {
                Handle(peer, frame);
                return true;
            }
            catch (Exception e)
            {
                CloseBadPeer(peer, e.Message);
                return false;
            }
        }

        private void Handle(Peer peer, byte[] frame)
        {
            var kind = _frames.KindOf(frame);
            if (peer.player == null)
            {
                HandleHello(peer, kind, frame);
            }
            else if (kind == NetMessageKind.SnapshotProgress)
            {
                ReadSnapshotProgress(peer, frame);
            }
            else if (kind == NetMessageKind.Command)
            {
                HandleCommand(peer, frame);
            }
            else if (kind == NetMessageKind.Message)
            {
                _game.OnMessage(peer.player.id, _frames.BodyOf(frame));
            }
            else if (kind == NetMessageKind.AdminChallengeRequest)
            {
                SendAdminChallenge(peer);
            }
            else if (kind == NetMessageKind.AdminLogin)
            {
                HandleAdminLogin(peer, frame);
            }
            else if (kind == NetMessageKind.AdminCommand)
            {
                HandleAdminCommand(peer, frame);
            }
        }

        private void SetAdmin(Peer peer, bool isAdmin, byte[] key)
        {
            if (peer?.player == null)
            {
                return;
            }

            peer.isAdmin = isAdmin;
            peer.player.isAdmin = isAdmin;
            _playersChanged = true;
            Send(peer, _frames.Encode(NetMessageKind.AdminState, new AdminStateMessage { isAdmin = isAdmin, key = key }));
        }

        private void SendAdminChallenge(Peer peer)
        {
            peer.adminNonce = _passwordProof.NewRandom();
            Send(peer, _frames.Encode(NetMessageKind.AdminChallenge, new ChallengeMessage { nonce = peer.adminNonce, salt = _passwordSalt }));
        }

        // The same cooldown as a wrong join password, so guessing is just as slow.
        private void HandleAdminLogin(Peer peer, byte[] frame)
        {
            var login = _frames.DecodePlain<AdminLoginMessage>(frame);
            var nonce = peer.adminNonce;
            peer.adminNonce = null;

            var isCoolingDown = _passwordCooldowns.ContainsKey(peer.link.Address);
            var canCheck = _settings.admin != null && nonce != null && login?.proof != null && !isCoolingDown;
            var isRight = canCheck && IsAdminProof(login.proof, nonce);
            if (canCheck && !isRight)
            {
                StartPasswordCooldown(peer.link.Address);
                Log(NetLogLevel.Warn, $"Wrong admin password or key from {peer.link.Address}");
            }

            if (isRight)
            {
                Log(NetLogLevel.Info, $"{peer.player.name} is admin");
            }

            // A login that failed or couldn't be checked never demotes: the player keeps what they had.
            SetAdmin(peer, isRight || peer.isAdmin, null);
        }

        // The admin password's key, or a key a promoted player kept.
        private bool IsAdminProof(byte[] proof, byte[] nonce)
        {
            if (_adminKey != null && _passwordProof.Matches(proof, _passwordProof.ProofOf(_adminKey, nonce)))
            {
                return true;
            }

            foreach (var key in _settings.admin.Keys)
            {
                if (_passwordProof.Matches(proof, _passwordProof.ProofOf(key, nonce)))
                {
                    return true;
                }
            }

            return false;
        }

        private void HandleAdminCommand(Peer peer, byte[] frame)
        {
            var message = _frames.DecodePlain<AdminCommandMessage>(frame);
            NetAdminReply reply;
            if (!peer.isAdmin || _settings.admin == null)
            {
                reply = new NetAdminReply { ok = false, message = "Only an admin can do that." };
            }
            else if (message?.command == null)
            {
                reply = new NetAdminReply { ok = false, message = "The command was not understood." };
            }
            else
            {
                Log(NetLogLevel.Info, $"Admin {peer.player.name}: {message.command} {message.argument}");
                reply = _settings.admin.Run(peer.player.id, message.command, message.argument);
            }

            Send(peer, _frames.Encode(NetMessageKind.AdminReply, new AdminReplyMessage { ok = reply.ok, message = reply.message }));
        }

        private void HandleHello(Peer peer, NetMessageKind kind, byte[] frame)
        {
            if (kind != NetMessageKind.Hello)
            {
                return;
            }

            var hello = _frames.DecodePlain<HelloMessage>(frame);
            if (hello != null)
            {
                Greet(peer, hello);
            }
        }

        // Everything sent goes through here, so the end of the frame puts it on the wire.
        private void Send(Peer peer, byte[] frame)
        {
            peer.link.Send(frame);
            _needsFlush = true;
        }

        // A command without bytes still reaches the game, so the player gets an answer.
        private void HandleCommand(Peer peer, byte[] frame)
        {
            var message = _frames.DecodePlain<CommandMessage>(frame);
            if (message != null)
            {
                _game.OnCommand(peer.player.id, message.request, message.bytes ?? Array.Empty<byte>());
            }
        }

        private void CloseBadPeer(Peer peer, string reason)
        {
            Log(NetLogLevel.Warn, $"Closed a peer at {peer.link.Address}: {reason}");
            peer.link.Close();
        }

        private void Greet(Peer peer, HelloMessage hello)
        {
            var refusal = Check(peer, hello);
            if (refusal != NetRefusal.None)
            {
                if (refusal == NetRefusal.WrongPassword)
                {
                    StartPasswordCooldown(peer.link.Address);
                }

                Send(peer, _frames.Encode(NetMessageKind.Refused, new RefusedMessage { reason = (int)refusal, version = _game.Version }));
                peer.refusedFor = RefusedGraceSeconds;
                return;
            }

            peer.player = new NetPlayer
            {
                id = _nextPlayerId++,
                name = SanitiseName(hello.name),
                color = SanitiseColor(hello.color),
            };
            _playersChanged = true;
            RebuildPlayers();

            Send(peer, _frames.Encode(NetMessageKind.Welcome, new WelcomeMessage
            {
                playerId = peer.player.id,
                players = _players,
                inLobby = IsInLobby,
                hasAdmin = _adminKey != null,
            }));

            if (IsInLobby)
            {
                Send(peer, EncodeLobby());
            }

            PlayerJoined?.Invoke(peer.player);
        }

        private void UpdateSnapshotUploads(float deltaSeconds)
        {
            if (IsInLobby)
            {
                return;
            }

            var active = 0;
            foreach (var peer in _peers)
            {
                if (!peer.link.IsConnected || peer.snapshotBytes == 0)
                {
                    continue;
                }

                peer.snapshotIdleSeconds += deltaSeconds;
                if (peer.snapshotIdleSeconds >= SnapshotIdleTimeoutSeconds)
                {
                    peer.link.Close();
                    continue;
                }

                active++;
            }

            var slots = Math.Max(1, _settings.maxWorldUploads);
            foreach (var peer in _peers)
            {
                if (!IsJoined(peer) || peer.hasWorld)
                {
                    continue;
                }

                if (active >= slots)
                {
                    peer.snapshotNoticeIn -= deltaSeconds;
                    if (peer.snapshotNoticeIn <= 0f)
                    {
                        Send(peer, SnapshotQueuedFrame);
                        peer.snapshotNoticeIn = SnapshotQueueNoticeSeconds;
                    }
                    continue;
                }

                // The others get their updates first, so the world this player gets is where their
                // stream stands: a game that sends every player the same updates needs that.
                if (!_roundSent)
                {
                    SendUpdates(true);
                }

                if (TrySendWorld(peer))
                {
                    active++;
                }
            }
        }

        private void ReadSnapshotProgress(Peer peer, byte[] frame)
        {
            if (peer.snapshotBytes == 0)
            {
                return;
            }

            var received = _frames.DecodePlain<int>(frame);
            if (received <= peer.snapshotReceived || received > peer.snapshotBytes)
            {
                return;
            }

            peer.snapshotReceived = received;
            peer.snapshotIdleSeconds = 0f;
            if (received == peer.snapshotBytes)
            {
                peer.snapshotBytes = 0;
            }
        }

        private bool TrySendWorld(Peer peer)
        {
            try
            {
                // Set first: a world that could not be written is not tried again.
                peer.hasWorld = true;
                var snapshot = _game.WriteSnapshot(peer.player.id);
                peer.snapshotBytes = snapshot.Length;
                SendSnapshot(peer, snapshot);
                WorldSent?.Invoke(peer.player.id);
                return peer.link.IsConnected;
            }
            catch (Exception e)
            {
                Log(NetLogLevel.Error, $"Could not send the join snapshot: {e}");
                peer.link.Close();
                return false;
            }
        }

        // Not restarted by a refusal during the cooldown, so retrying can't lock an honest player out.
        private void StartPasswordCooldown(string address)
        {
            if (!_passwordCooldowns.ContainsKey(address))
            {
                _passwordCooldowns[address] = WrongPasswordCooldownSeconds;
            }
        }

        private NetRefusal Check(Peer peer, HelloMessage hello)
        {
            var link = peer.link;
            if (_settings.bans != null && _settings.bans.IsBanned(link.Address))
            {
                return NetRefusal.Banned;
            }

            // Cooling down: refused without reading the password.
            if (_passwordCooldowns.ContainsKey(link.Address))
            {
                return NetRefusal.WrongPassword;
            }

            var isOtherGame = hello.protocol != NetProtocol.Version || !IsSame(hello.fingerprint, _game.Fingerprint());
            if (isOtherGame)
            {
                return NetRefusal.VersionMismatch;
            }

            if (!HasPassword(peer, hello))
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

        // The proof answers this peer's own nonce, so one recorded on another link fails.
        private bool HasPassword(Peer peer, HelloMessage hello)
        {
            if (_passwordKey == null)
            {
                return true;
            }

            return _passwordProof.Matches(hello.proof, _passwordProof.ProofOf(_passwordKey, peer.nonce));
        }

        private static string SanitiseName(string name)
        {
            if (name == null)
            {
                return "";
            }

            var cleaned = name.Replace("<", "").Replace(">", "").Trim();
            return cleaned.Length > MaxNameLength ? cleaned.Substring(0, MaxNameLength) : cleaned;
        }

        private static string SanitiseColor(string color)
        {
            var isHex = IsHexColor(color);
            return isHex ? color : "";
        }

        // '#' then 6 or 8 hex digits.
        private static bool IsHexColor(string color)
        {
            if (string.IsNullOrEmpty(color) || color[0] != '#')
            {
                return false;
            }

            var digits = color.Length - 1;
            if (digits != 6 && digits != 8)
            {
                return false;
            }

            for (var i = 1; i < color.Length; i++)
            {
                if (!Uri.IsHexDigit(color[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private void SendSnapshot(Peer peer, byte[] snapshot)
        {
            var count = Math.Max(1, (snapshot.Length + SnapshotPartBytes - 1) / SnapshotPartBytes);
            for (var index = 0; index < count; index++)
            {
                var offset = index * SnapshotPartBytes;
                var length = Math.Min(SnapshotPartBytes, snapshot.Length - offset);
                var part = new byte[length];
                Buffer.BlockCopy(snapshot, offset, part, 0, length);
                Send(peer, _frames.Encode(NetMessageKind.SnapshotPart, new SnapshotPartMessage
                {
                    index = index,
                    count = count,
                    totalBytes = snapshot.Length,
                    bytes = part,
                }));
            }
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
            foreach (var peer in _peers)
            {
                var ready = peer.hasWorld && peer.link.IsConnected;
                if (ready && (round || peer.replies.Count > 0))
                {
                    SendUpdate(peer);
                }
            }
        }

        // Something goes out even when nothing changed, so the client can tell a quiet host from a lost one.
        private void SendUpdate(Peer peer)
        {
            var update = _game.WriteUpdate(peer.player.id);
            Send(peer, update != null ? _frames.Wrap(NetMessageKind.Update, update) : IdleFrame);

            foreach (var reply in peer.replies)
            {
                Send(peer, _frames.Encode(NetMessageKind.Reply, reply));
                ReplySent?.Invoke(peer.player.id, reply.request);
            }

            peer.replies.Clear();
            UpdatesSent++;
        }

        private void CountDownPasswordCooldowns(float deltaSeconds)
        {
            if (_passwordCooldowns.Count == 0)
            {
                return;
            }

            _cooldownAddresses.Clear();
            _cooldownAddresses.AddRange(_passwordCooldowns.Keys);
            _expiredAddresses.Clear();
            foreach (var address in _cooldownAddresses)
            {
                var secondsLeft = _passwordCooldowns[address] - deltaSeconds;
                if (secondsLeft > 0f)
                {
                    _passwordCooldowns[address] = secondsLeft;
                }
                else
                {
                    _expiredAddresses.Add(address);
                }
            }

            foreach (var address in _expiredAddresses)
            {
                _passwordCooldowns.Remove(address);
            }
        }

        private void CloseRefused(float deltaSeconds)
        {
            foreach (var peer in _peers)
            {
                if (peer.refusedFor <= 0f)
                {
                    continue;
                }

                peer.refusedFor -= deltaSeconds;
                if (peer.refusedFor <= 0f)
                {
                    peer.link.Close();
                }
            }
        }

        private void CloseOverdueHellos(float deltaSeconds)
        {
            foreach (var peer in _peers)
            {
                if (peer.player != null || peer.refusedFor > 0f)
                {
                    continue;
                }

                peer.pendingFor += deltaSeconds;
                if (peer.pendingFor >= HelloDeadlineSeconds)
                {
                    peer.link.Close();
                }
            }
        }

        private void RemoveDropped()
        {
            var joinedPeerLeft = false;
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
                    PlayerLeft?.Invoke(peer.player.id, ConnectedPlayerCount);
                }
            }

            if (joinedPeerLeft)
            {
                _playersChanged = true;
                RebuildPlayers();
            }
        }

        private void BroadcastPlayers()
        {
            SendToJoined(() => _frames.Encode(NetMessageKind.Players, new PlayersMessage { players = _players }));
        }

        private byte[] EncodeLobby()
        {
            _lobbyState ??= _writeLobby?.Invoke() ?? Array.Empty<byte>();
            return _frames.Encode(NetMessageKind.Lobby, new LobbyMessage { state = _lobbyState });
        }

        // Encodes only when someone has joined: a host alone sends nothing, and the first encode of a kind is slow.
        private void SendToJoined(Func<byte[]> encode)
        {
            byte[] message = null;
            foreach (var peer in _peers)
            {
                if (IsJoined(peer))
                {
                    message ??= encode();
                    Send(peer, message);
                }
            }
        }

        private void RebuildPlayers()
        {
            _players.Clear();
            if (_settings.hasHostPlayer)
            {
                _players.Add(_hostPlayer);
            }
            foreach (var peer in _peers)
            {
                if (IsJoined(peer))
                {
                    _players.Add(peer.player);
                }
            }
        }

        private static bool IsJoined(Peer peer)
        {
            return peer.player != null && peer.link.IsConnected;
        }

        private Peer FindPeer(int playerId)
        {
            foreach (var peer in _peers)
            {
                if (peer.player != null && peer.player.id == playerId)
                {
                    return peer;
                }
            }

            return null;
        }

        private void Log(NetLogLevel level, string message)
        {
            Logged?.Invoke(level, message);
        }

        private class Peer
        {
            public ITransport link;
            public byte[] nonce;
            public NetPlayer player;

            // The world went to this player, or was tried: updates follow.
            public bool hasWorld;
            public float refusedFor;
            public float pendingFor;
            public int snapshotBytes;
            public int snapshotReceived;
            public float snapshotIdleSeconds;
            public float snapshotNoticeIn;
            public readonly List<ReplyMessage> replies = new();
            public readonly PeerBudget budget = new();
            public byte[] adminNonce;
            public bool isAdmin;
        }
    }
}
