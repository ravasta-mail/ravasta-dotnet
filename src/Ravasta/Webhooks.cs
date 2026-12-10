using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ravasta;

/// <summary>The delivery is not authentic or is too old to trust.</summary>
public class WebhookVerificationException : RavastaException
{
    public WebhookVerificationException(string message) : base(message) { }
}

/// <summary>The timestamp is not a number, or no listed signature matches.</summary>
public sealed class WebhookSignatureException : WebhookVerificationException
{
    public WebhookSignatureException(string message = "webhook signature does not match") : base(message) { }
}

/// <summary>The signature is good but the timestamp is more than five minutes from now.</summary>
public sealed class WebhookStaleException : WebhookVerificationException
{
    public WebhookStaleException() : base("webhook timestamp is outside the replay window") { }
}

/// <summary>
/// Webhook signature helpers. The MAC is HMAC-SHA256 over "&lt;unix seconds&gt;.&lt;raw body&gt;", keyed with the
/// whole secret string (its "whsec_" prefix included), sent as <c>Webhook-Signature: v1=&lt;hex&gt;</c>.
/// </summary>
public static class WebhookSignature
{
    public const string HeaderId = "Webhook-Id";
    public const string HeaderTimestamp = "Webhook-Timestamp";
    public const string HeaderSignature = "Webhook-Signature";

    /// <summary>How far a timestamp may be from now, either way.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    /// <summary>Returns the Webhook-Signature value ("v1=&lt;hex&gt;") for a body. Exposed mainly so tests can sign deliveries.</summary>
    public static string Sign(string secret, long unixSeconds, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(unixSeconds.ToString(CultureInfo.InvariantCulture) + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message, prefix.Length);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message);
        return "v1=" + Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static string Sign(string secret, long unixSeconds, string body) =>
        Sign(secret, unixSeconds, Encoding.UTF8.GetBytes(body));

    /// <summary>
    /// Checks a delivery. Pass the RAW request body (re-encoded JSON will not match) and the Webhook-Timestamp
    /// and Webhook-Signature header values. The signature header may list several space-separated signatures
    /// while a secret is rotated; one match is enough. Throws <see cref="WebhookSignatureException"/> or
    /// <see cref="WebhookStaleException"/>. <paramref name="now"/> defaults to the current time.
    /// </summary>
    public static void Verify(string secret, string? timestampHeader, string? signatureHeader, byte[] body, DateTimeOffset? now = null)
    {
        if (!long.TryParse(timestampHeader, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds))
        {
            throw new WebhookSignatureException("webhook timestamp is not a number");
        }

        var expected = Encoding.ASCII.GetBytes(Sign(secret, seconds, body));
        var matched = false;

        // No early exit: keep the work independent of which candidate matched.
        foreach (var candidate in (signatureHeader ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), expected))
            {
                matched = true;
            }
        }

        if (!matched)
        {
            throw new WebhookSignatureException();
        }

        var age = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() - seconds;
        if (Math.Abs(age) > Tolerance.TotalSeconds)
        {
            throw new WebhookStaleException();
        }
    }

    public static void Verify(string secret, string? timestampHeader, string? signatureHeader, string body, DateTimeOffset? now = null) =>
        Verify(secret, timestampHeader, signatureHeader, Encoding.UTF8.GetBytes(body), now);
}
