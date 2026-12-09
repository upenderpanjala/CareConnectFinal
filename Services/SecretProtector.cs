using Microsoft.AspNetCore.DataProtection;

namespace CareConnect.Services
{
    /// <summary>
    /// Encrypts channel secrets (SFTP password, MLLP certificate password) before they are
    /// stored, using ASP.NET Core Data Protection. Stored form: "enc:" + protected text.
    /// Values without the prefix (saved before encryption existed) are returned as-is and
    /// get encrypted the next time the channel is saved with a new secret.
    /// NOTE: Data Protection keys live in the Windows user profile by default. Back them up
    /// (or configure a shared key ring) before moving CareConnect to another server,
    /// otherwise saved secrets cannot be decrypted and must be re-entered.
    /// </summary>
    public sealed class SecretProtector
    {
        private const string Prefix = "enc:";
        private readonly IDataProtector _p;

        public SecretProtector(IDataProtectionProvider provider) =>
            _p = provider.CreateProtector("CareConnect.ChannelSecrets.v1");

        public string? Protect(string? plain) =>
            string.IsNullOrEmpty(plain) ? plain : Prefix + _p.Protect(plain);

        public string? Unprotect(string? stored)
        {
            if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix, StringComparison.Ordinal))
                return stored;
            try { return _p.Unprotect(stored[Prefix.Length..]); }
            catch { return null; }   // key ring changed: treat as missing so the log shows an auth failure
        }
    }
}
