using System.Security.Cryptography;
using System.Text;

namespace ProjectTracker.API.Services.WhatsApp
{
    /// <summary>Checks Meta's X-Hub-Signature-256 header ("sha256=&lt;hex HMAC-SHA256 of the raw body with the App Secret&gt;").</summary>
    public static class WhatsAppSignature
    {
        public static bool IsValid(string appSecret, byte[] body, string? header)
        {
            if (string.IsNullOrEmpty(appSecret) || string.IsNullOrWhiteSpace(header)) return false;
            const string prefix = "sha256=";
            if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            byte[] given;
            try { given = Convert.FromHexString(header[prefix.Length..].Trim()); }
            catch (FormatException) { return false; }
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
            return CryptographicOperations.FixedTimeEquals(expected, given);
        }
    }
}
