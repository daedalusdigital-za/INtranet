using System.Security.Cryptography;
using System.Text;

namespace ProjectTracker.API.Services.Integrations
{
    /// <summary>
    /// Encrypts admin-entered secrets (API keys, passwords, tokens) before they are written to the
    /// SystemSettings table, and decrypts them when the configuration provider loads them.
    ///
    /// AES-256-GCM with a key derived from <c>JwtSettings:SecretKey</c> — that value already has to
    /// exist and be stable for the app to run, so there is no new key material to manage, and a
    /// database backup on its own does not expose the credentials. Values are stored as
    /// <c>enc:v1:&lt;base64(nonce | tag | ciphertext)&gt;</c>; anything without that prefix is treated as
    /// plain text (older rows, e.g. the original Google Maps key).
    /// </summary>
    public static class SecretProtector
    {
        private const string Prefix = "enc:v1:";
        private static byte[]? _key;

        public static void Initialize(string? jwtSecret)
        {
            var material = string.IsNullOrWhiteSpace(jwtSecret) ? "projecttracker-integrations-fallback" : jwtSecret;
            _key = SHA256.HashData(Encoding.UTF8.GetBytes("integrations:" + material));
        }

        public static bool IsProtected(string? value) => value != null && value.StartsWith(Prefix, StringComparison.Ordinal);

        public static string Protect(string plain)
        {
            var key = _key ?? throw new InvalidOperationException("SecretProtector not initialised");
            var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
            var bytes = Encoding.UTF8.GetBytes(plain);
            var cipher = new byte[bytes.Length];
            var tag = new byte[AesGcm.TagByteSizes.MaxSize];
            using var aes = new AesGcm(key, tag.Length);
            aes.Encrypt(nonce, bytes, cipher, tag);
            var blob = new byte[nonce.Length + tag.Length + cipher.Length];
            Buffer.BlockCopy(nonce, 0, blob, 0, nonce.Length);
            Buffer.BlockCopy(tag, 0, blob, nonce.Length, tag.Length);
            Buffer.BlockCopy(cipher, 0, blob, nonce.Length + tag.Length, cipher.Length);
            return Prefix + Convert.ToBase64String(blob);
        }

        /// <summary>Returns the plain value; non-encrypted input is returned unchanged. Undecryptable input returns null.</summary>
        public static string? Unprotect(string? stored)
        {
            if (stored == null || !IsProtected(stored)) return stored;
            var key = _key;
            if (key == null) return null;
            try
            {
                var blob = Convert.FromBase64String(stored[Prefix.Length..]);
                var nonceLen = AesGcm.NonceByteSizes.MaxSize;
                var tagLen = AesGcm.TagByteSizes.MaxSize;
                if (blob.Length < nonceLen + tagLen) return null;
                var nonce = blob.AsSpan(0, nonceLen);
                var tag = blob.AsSpan(nonceLen, tagLen);
                var cipher = blob.AsSpan(nonceLen + tagLen);
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(key, tagLen);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                return null;
            }
        }
    }
}
