using System.Security.Cryptography;
using System.Text;
using ProjectTracker.API.Services.WhatsApp;
using Xunit;

namespace CallCentre.Tests;

public class WhatsAppSignatureTests
{
    private static string Sig(string secret, string body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    [Fact] public void WhatsAppSignature_accepts_valid() =>
        Assert.True(WhatsAppSignature.IsValid("s3cret", "{}"u8.ToArray(), Sig("s3cret", "{}")));

    [Fact] public void WhatsAppSignature_accepts_uppercase_hex() =>
        Assert.True(WhatsAppSignature.IsValid("s3cret", "{}"u8.ToArray(), Sig("s3cret", "{}").ToUpperInvariant().Replace("SHA256=", "sha256=")));

    [Fact] public void WhatsAppSignature_rejects_tampered_body() =>
        Assert.False(WhatsAppSignature.IsValid("s3cret", "{\"a\":1}"u8.ToArray(), Sig("s3cret", "{}")));

    [Fact] public void WhatsAppSignature_rejects_missing_header() =>
        Assert.False(WhatsAppSignature.IsValid("s3cret", "{}"u8.ToArray(), null));

    [Fact] public void WhatsAppSignature_rejects_wrong_secret() =>
        Assert.False(WhatsAppSignature.IsValid("other", "{}"u8.ToArray(), Sig("s3cret", "{}")));

    [Fact] public void WhatsAppSignature_rejects_when_no_secret_configured() =>
        Assert.False(WhatsAppSignature.IsValid("", "{}"u8.ToArray(), Sig("", "{}")));
}
