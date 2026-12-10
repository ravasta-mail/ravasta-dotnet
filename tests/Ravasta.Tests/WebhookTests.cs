namespace Ravasta.Tests;

public class WebhookTests
{
    private const string Secret = "whsec_testsecret0123456789";
    private const long Ts = 1700000000;
    private const string Body = "{\"id\":\"evt_1\",\"type\":\"email.delivered\"}";
    private const string Vector = "v1=e75940b1ca99f98bdf45ae27fa0662cbc4d2baa8f2ba081779190809f71ac549";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(Ts);

    [Fact]
    public void SignMatchesTestVector() => Assert.Equal(Vector, WebhookSignature.Sign(Secret, Ts, Body));

    [Fact]
    public void VerifyAcceptsGoodDelivery() =>
        WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body, Now);

    [Fact]
    public void VerifyUsesCurrentTimeByDefault()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        WebhookSignature.Verify(Secret, now.ToString(), WebhookSignature.Sign(Secret, now, Body), Body);
        Assert.Throws<WebhookStaleException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body));
    }

    [Fact]
    public void TamperedBodyFails() =>
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body + " ", Now));

    [Fact]
    public void TamperedTimestampAndWrongSecretFail()
    {
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, (Ts + 1).ToString(), Vector, Body, Now));
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify("whsec_other", Ts.ToString(), Vector, Body, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public void NonIntegerTimestampFails(string ts) =>
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, ts, Vector, Body, Now));

    [Fact]
    public void MissingOrEmptySignatureFails()
    {
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), "", Body, Now));
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), null, Body, Now));
    }

    [Fact]
    public void StaleAndFutureTimestampsFail()
    {
        Assert.Throws<WebhookStaleException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body, Now.AddSeconds(301)));
        Assert.Throws<WebhookStaleException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body, Now.AddSeconds(-301)));
        WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body, Now.AddSeconds(300));
        WebhookSignature.Verify(Secret, Ts.ToString(), Vector, Body, Now.AddSeconds(-300));
    }

    [Fact]
    public void BadSignatureIsCheckedBeforeStaleness() =>
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), "v1=00", Body, Now.AddDays(1)));

    [Fact]
    public void SignatureRotationAnyCandidateMatches()
    {
        var old = WebhookSignature.Sign("whsec_old", Ts, Body);
        WebhookSignature.Verify(Secret, Ts.ToString(), old + " " + Vector, Body, Now);
        WebhookSignature.Verify(Secret, Ts.ToString(), Vector + "  " + old, Body, Now);
        Assert.Throws<WebhookSignatureException>(() => WebhookSignature.Verify(Secret, Ts.ToString(), old + " v1=beef", Body, Now));
    }

    [Fact]
    public void ExceptionsDeriveFromBase()
    {
        Assert.IsAssignableFrom<RavastaException>(new WebhookSignatureException());
        Assert.IsAssignableFrom<WebhookVerificationException>(new WebhookStaleException());
    }
}
