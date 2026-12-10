using static Ravasta.Tests.MockServer;

namespace Ravasta.Tests;

public class ClientTests
{
    private static readonly SendEmailRequest Msg = new() { From = "a@x.test", To = new[] { "b@y.test" }, Subject = "Hi", Text = "yo" };
    private static readonly object Receipt = new { id = "e1", status = "queued", stream = "transactional", test_mode = false };

    [Fact]
    public async Task SendSuccessHeadersAndBody()
    {
        using var m = new MockServer(Ok(202, Receipt, new() { ["Idempotent-Replayed"] = "true" }));
        using var c = m.Client();
        var got = await c.Emails.SendAsync(Msg);
        Assert.Equal("e1", got.Id);
        Assert.True(got.Replayed);
        var r = m.Requests[0];
        Assert.Equal("POST", r.Method);
        Assert.Equal("/v1/emails", r.Path);
        Assert.Equal("Bearer " + Key, r.Headers["Authorization"]);
        Assert.Equal("ravasta-dotnet/" + RavastaClient.Version, r.Headers["User-Agent"]);
        Assert.Equal("application/json", r.Headers["Accept"]);
        Assert.StartsWith("application/json", r.Headers["Content-Type"]);
        Assert.Contains("\"subject\":\"Hi\"", r.Body);
        Assert.Contains("\"to\":[\"b@y.test\"]", r.Body);
        Assert.DoesNotContain("template_id", r.Body);
    }

    [Fact]
    public async Task GetSendsNoBodyOrContentType()
    {
        using var m = new MockServer(Ok(200, new { id = "e1" }));
        using var c = m.Client();
        await c.Emails.GetAsync("e1");
        Assert.False(m.Requests[0].Headers.ContainsKey("Content-Type"));
        Assert.False(m.Requests[0].Headers.ContainsKey("Idempotency-Key"));
    }

    [Fact]
    public async Task IdempotencyKeyGivenAndGenerated()
    {
        using var m = new MockServer(Ok(202, Receipt));
        using var c = m.Client();
        await c.Emails.SendAsync(Msg, "order-42");
        await c.Emails.SendAsync(Msg);
        Assert.Equal("order-42", m.Requests[0].Headers["Idempotency-Key"]);
        var generated = m.Requests[1].Headers["Idempotency-Key"];
        Assert.StartsWith("ravasta-dotnet-", generated);
        Assert.True(generated.Length >= 20);
    }

    [Fact]
    public async Task SendBatchAndGet()
    {
        using var m = new MockServer(Ok(202, new[] { Receipt, Receipt }));
        using var c = m.Client();
        var rs = await c.Emails.SendBatchAsync(new[] { Msg, Msg });
        Assert.Equal(2, rs.Count);
        Assert.StartsWith("{\"emails\":[", m.Requests[0].Body);
        Assert.Equal("/v1/emails/batch", m.Requests[0].Path);
        Assert.NotEmpty(m.Requests[0].Headers["Idempotency-Key"]);

        using var m2 = new MockServer(Ok(200, new
        {
            id = "e1",
            status = "delivered",
            recipient_count = 1,
            submitted_at = "2026-01-02T03:04:05Z",
            recipients = new[] { new { email = "b@y.test", delivered_at = "2026-01-02T03:04:09Z", failed_at = (string?)null } },
        }));
        using var c2 = m2.Client();
        var got = await c2.Emails.GetAsync("e1");
        Assert.Equal("delivered", got.Status);
        Assert.Equal(2026, got.SubmittedAt.Year);
        Assert.NotNull(got.Recipients![0].DeliveredAt);
        Assert.Null(got.Recipients[0].FailedAt);
    }

    [Theory]
    [InlineData(400, "invalid_json", typeof(BadRequestException))]
    [InlineData(401, "invalid_api_key", typeof(AuthenticationException))]
    [InlineData(403, "insufficient_scope", typeof(PermissionDeniedException))]
    [InlineData(404, "not_found", typeof(NotFoundException))]
    [InlineData(409, "domain_exists", typeof(ConflictException))]
    [InlineData(422, "validation_failed", typeof(ValidationException))]
    [InlineData(429, "rate_limited", typeof(RateLimitException))]
    [InlineData(500, "internal_error", typeof(ServerException))]
    [InlineData(418, "teapot", typeof(ApiException))]
    public async Task ErrorClasses(int status, string code, Type expected)
    {
        using var m = new MockServer(Err(status, code, "boom"));
        using var c = m.Client(maxRetries: 0);
        var e = await Assert.ThrowsAnyAsync<ApiException>(() => c.Usage.GetAsync());
        Assert.Equal(expected, e.GetType());
        Assert.IsAssignableFrom<RavastaException>(e);
        Assert.Equal(status, e.Status);
        Assert.Equal(code, e.Code);
        Assert.Equal("boom", e.Message);
        Assert.Equal("req_1", e.RequestId);
    }

    [Fact]
    public async Task ValidationDetailsAndResourceId()
    {
        using var m = new MockServer(new Step
        {
            Status = 422,
            Body = "{\"error\":{\"code\":\"validation_failed\",\"message\":\"bad\",\"resource_id\":\"r9\",\"details\":[{\"field\":\"emails[3].to\",\"message\":\"required\"}]}}",
        });
        using var c = m.Client();
        var e = await Assert.ThrowsAsync<ValidationException>(() => c.Emails.SendAsync(Msg));
        Assert.Equal("emails[3].to", Assert.Single(e.Details).Field);
        Assert.Equal("required", e.Details[0].Message);
        Assert.Equal("r9", e.ResourceId);
        Assert.Single(m.Requests); // 422 is never retried
    }

    [Fact]
    public async Task NonEnvelopeErrorBody()
    {
        using var m = new MockServer(new Step { Status = 400, Body = "<html>nope</html>", Headers = new() { ["X-Request-Id"] = "gw-9" } });
        using var c = m.Client();
        var e = await Assert.ThrowsAsync<BadRequestException>(() => c.Usage.GetAsync());
        Assert.Equal("unexpected_response", e.Code);
        Assert.Equal("gw-9", e.RequestId);
        Assert.Equal(400, e.Status);
    }

    [Fact]
    public async Task Retry429HonoursRetryAfter()
    {
        using var m = new MockServer(Err(429, "rate_limited", "slow", new() { ["Retry-After"] = "3" }), Ok(200, new { emails_sent = 5 }));
        using var c = m.Client();
        var u = await c.Usage.GetAsync();
        Assert.Equal(5, u.EmailsSent);
        Assert.Equal(new[] { TimeSpan.FromSeconds(3) }, m.Slept);
    }

    [Fact]
    public async Task RetryAfterOverCapIsReportedNotSlept()
    {
        using var m = new MockServer(Err(429, "rate_limited", "slow", new() { ["Retry-After"] = "600" }));
        using var c = m.Client();
        var e = await Assert.ThrowsAsync<RateLimitException>(() => c.Usage.GetAsync());
        Assert.Equal(TimeSpan.FromSeconds(600), e.RetryAfter);
        Assert.Empty(m.Slept);
        Assert.Single(m.Requests);
    }

    [Fact]
    public async Task Retry5xxGetAndKeyedSendReuseKey()
    {
        using var m = new MockServer(Err(503, "unavailable", "x"), Ok(202, Receipt));
        using var c = m.Client();
        await c.Emails.SendAsync(Msg);
        Assert.Equal(2, m.Requests.Count);
        var slept = Assert.Single(m.Slept);
        Assert.True(slept <= TimeSpan.FromMilliseconds(500));
        var key = m.Requests[0].Headers["Idempotency-Key"];
        Assert.NotEmpty(key);
        Assert.Equal(key, m.Requests[1].Headers["Idempotency-Key"]);

        using var m2 = new MockServer(Err(500, "internal_error", "x"), Ok(200, new { }));
        using var c2 = m2.Client();
        await c2.Usage.GetAsync();
        Assert.Equal(2, m2.Requests.Count);
    }

    [Fact]
    public async Task NoRetryOn5xxForUnkeyedWrites()
    {
        using var m = new MockServer(Err(500, "internal_error", "x"), Ok(201, new { }));
        using var c = m.Client();
        await Assert.ThrowsAsync<ServerException>(() => c.Domains.CreateAsync("a.test"));
        Assert.Single(m.Requests);

        using var w = new MockServer(Err(502, "bad_gateway", "x"), Ok(201, new { }));
        using var cw = w.Client();
        await Assert.ThrowsAsync<ServerException>(() => cw.Webhooks.CreateAsync(new CreateWebhookRequest { Url = "https://h.test/hook" }));
        Assert.Single(w.Requests);

        // A 429 was refused before it ran, so it may repeat.
        using var m2 = new MockServer(Err(429, "rate_limited", "x"), Ok(201, new { id = "d1" }));
        using var c2 = m2.Client();
        Assert.Equal("d1", (await c2.Domains.CreateAsync("a.test")).Id);
        Assert.Equal(2, m2.Requests.Count);
    }

    [Fact]
    public async Task GivesUpAfterMaxRetries()
    {
        using var m = new MockServer(Err(503, "unavailable", "down"));
        using var c = m.Client(maxRetries: 2);
        var e = await Assert.ThrowsAsync<ServerException>(() => c.Usage.GetAsync());
        Assert.Equal(503, e.Status);
        Assert.Equal(3, m.Requests.Count);
        Assert.Equal(2, m.Slept.Count);
        Assert.True(m.Slept[1] <= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task NetworkErrorRetriedThenConnectionException()
    {
        using var m = new MockServer(new Step { Drop = true }, Ok(200, new { emails_sent = 1 }));
        using var c = m.Client();
        await c.Usage.GetAsync();
        Assert.Equal(2, m.Requests.Count);

        using var m2 = new MockServer(new Step { Drop = true });
        using var c2 = m2.Client(maxRetries: 1);
        var e = await Assert.ThrowsAsync<ConnectionException>(() => c2.Usage.GetAsync());
        Assert.Equal(2, m2.Requests.Count);
        Assert.IsAssignableFrom<RavastaException>(e);
        Assert.DoesNotContain("secretkey", e.ToString());
    }

    [Fact]
    public async Task NetworkErrorNotRetriedForUnkeyedWrite()
    {
        using var m = new MockServer(new Step { Drop = true }, Ok(201, new { }));
        using var c = m.Client();
        await Assert.ThrowsAsync<ConnectionException>(() => c.Domains.CreateAsync("a.test"));
        Assert.Single(m.Requests);
    }

    [Fact]
    public async Task ConnectionRefusedIsConnectionException()
    {
        var m = new MockServer(Ok(200, new { }));
        var c = m.Client(maxRetries: 0);
        m.Dispose();
        await Assert.ThrowsAsync<ConnectionException>(() => c.Usage.GetAsync());
        c.Dispose();
    }

    [Fact]
    public async Task TimeoutIsConnectionException()
    {
        using var slow = new SlowServer();
        using var c = new RavastaClient(Key, new RavastaClientOptions { BaseUrl = slow.BaseUrl, Timeout = TimeSpan.FromMilliseconds(150), MaxRetries = 0 });
        await Assert.ThrowsAsync<ConnectionException>(() => c.Usage.GetAsync());
    }

    [Fact]
    public async Task CancellationIsNotAConnectionException()
    {
        using var slow = new SlowServer();
        using var c = new RavastaClient(Key, new RavastaClientOptions { BaseUrl = slow.BaseUrl, MaxRetries = 0 });
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.Usage.GetAsync(cts.Token));
    }

    [Fact]
    public async Task RedirectsAreNotFollowed()
    {
        using var target = new MockServer(Ok(200, new { }));
        using var m = new MockServer(new Step { Status = 302, Headers = new() { ["Location"] = target.BaseUrl + "/v1/usage" } });
        using var c = m.Client();
        var e = await Assert.ThrowsAsync<ApiException>(() => c.Usage.GetAsync());
        Assert.Equal(302, e.Status);
        Assert.Empty(target.Requests);
    }

    [Fact]
    public async Task BaseUrlTrailingSlashAndHandlerOption()
    {
        using var m = new MockServer(Ok(200, new { }));
        using var c = new RavastaClient(Key, new RavastaClientOptions { BaseUrl = m.BaseUrl + "/", Handler = new HttpClientHandler { AllowAutoRedirect = false } });
        await c.Usage.GetAsync();
        Assert.Equal("/v1/usage", m.Requests[0].Path);
    }

    [Fact]
    public async Task ApiKeyDoesNotLeak()
    {
        using var m = new MockServer(Err(401, "invalid_api_key", "bad key"));
        using var c = m.Client();
        Assert.DoesNotContain("secretkey", c.ToString());
        var e = await Assert.ThrowsAsync<AuthenticationException>(() => c.Usage.GetAsync());
        Assert.DoesNotContain("secretkey", e.ToString());
        Assert.DoesNotContain("secretkey", e.Message);
        Assert.DoesNotContain("secretkey", System.Text.Json.JsonSerializer.Serialize(new { client = c.ToString() }));
    }
}
