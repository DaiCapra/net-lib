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

        // When each address may try again, on _clock. A wrong admin password keeps nobody from joining.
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

        public bool HasAdminPassword => _adminKey != null;

        public byte[] NewNonce()
        {
            return _proof.NewRandom();
        }

        public bool CanJoin(byte[] proof, byte[] nonce)
        {
            return _joinKey == null || Proves(proof, _joinKey, nonce);
        }

        public bool IsAdminPassword(byte[] proof, byte[] nonce)
        {
            return _adminKey != null && Proves(proof, _adminKey, nonce);
        }

        // The key a promoted player kept and proves here, or null.
        public byte[] FindAdminKey(byte[] proof, byte[] nonce)
        {
            return _settings.admin.Keys.FirstOrDefault(key => Proves(proof, key, nonce));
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

        private bool Proves(byte[] proof, byte[] key, byte[] nonce)
        {
            return _proof.Matches(proof, _proof.ProofOf(key, nonce));
        }
    }
}
