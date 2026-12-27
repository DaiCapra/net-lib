namespace Artmann.Net
{
    // The host's join and admin passwords for one hosted session, and the addresses that just got one wrong.
    internal class PasswordGate
    {
        private readonly PasswordProof _proof = new();
        private readonly NetHostSettings _settings;

        // No key: no password.
        private readonly byte[] _joinKey;
        private readonly byte[] _adminKey;

        // When each address (NetAddress.KeyOf) may try again, on _clock. A wrong admin password keeps nobody from joining.
        private readonly Dictionary<(string address, bool isAdmin), double> _cooldowns = new();
        private double _clock;

        public PasswordGate(NetHostSettings settings)
        {
            _settings = settings;
            Salt = _proof.NewRandom();
            _joinKey = string.IsNullOrEmpty(settings.password) ? null : _proof.KeyOf(settings.password, Salt);
            var hasAdmin = settings.admin != null && !string.IsNullOrEmpty(settings.adminPassword);
            _adminKey = hasAdmin ? _proof.AdminKeyOf(settings.adminPassword, Salt) : null;
        }

        public byte[] Salt { get; }

        // Someone can log in as admin here: with the password, or with the key of a promoted player.
        public bool HasAdminLogin => _adminKey != null || _settings.admin?.Keys.Count > 0;

        public byte[] NewNonce()
        {
            return _proof.NewRandom();
        }

        // binding, here and below: the ChannelBinding of the host's link to the player.
        public bool CanJoin(byte[] proof, byte[] nonce, byte[]? binding)
        {
            return _joinKey == null || _proof.Matches(proof, _proof.JoinProofOf(_joinKey, nonce, binding));
        }

        public bool IsAdminPassword(byte[] proof, byte[] nonce, byte[]? binding)
        {
            return _adminKey != null && _proof.Matches(proof, _proof.AdminProofOf(_adminKey, nonce, binding));
        }

        // A promoted player has the private key of this public one. One signature to check, however many keys there are.
        public bool IsAdminKey(byte[] publicKey, byte[] signature, byte[] nonce, byte[]? binding)
        {
            return IsPromoted(publicKey) && _proof.IsSignedByAdmin(publicKey, signature, nonce, binding);
        }

        // Another player's key would put their entry under this one's name.
        public bool IsNewAdminKey(byte[] publicKey)
        {
            return _proof.IsPublicKey(publicKey) && !IsPromoted(publicKey);
        }

        public bool IsCoolingDown(string address, bool isAdmin)
        {
            return _cooldowns.ContainsKey((address, isAdmin));
        }

        // Not restarted by a refusal during the cooldown, so retrying can't lock an honest player out.
        public void StartCooldown(string address, bool isAdmin)
        {
            _cooldowns.TryAdd((address, isAdmin), _clock + _settings.limits.wrongPasswordCooldownSeconds);
        }

        public void Update(float deltaSeconds)
        {
            _clock += deltaSeconds;
            foreach (var (key, endsAt) in _cooldowns)
            {
                if (_clock >= endsAt)
                {
                    // A dictionary allows this while it is read.
                    _cooldowns.Remove(key);
                }
            }
        }

        private bool IsPromoted(byte[] publicKey)
        {
            return publicKey != null && _settings.admin.Keys.Any(key => key.AsSpan().SequenceEqual(publicKey));
        }
    }
}
