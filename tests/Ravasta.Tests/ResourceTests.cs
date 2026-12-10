using System.Text;
using static Ravasta.Tests.MockServer;

namespace Ravasta.Tests;

public class ResourceTests
{
    private static Step Page(string[] ids, string? next) => Ok200Page(ids, next);

    private static Step Ok200Page(string[] ids, string? next)
    {
        var events = ids.Select(id => new { id, email_id = "e1", type = "delivered", occurred_at = "2026-01-01T00:00:00Z" }).ToArray();
        object pagination = next is null ? new { has_more = false } : new { has_more = true, next_cursor = next };
        return new Step { Status = 200, Body = System.Text.Json.JsonSerializer.Serialize(new { data = events, pagination }) };
    }

    [Fact]
    public async Task EventsListQueryAndPage()
    {
        using var m = new MockServer(Page(new[] { "a", "b" }, "cur2"));
        using var c = m.Client();
        var pg = await c.Events.ListAsync(new ListEventsParams { EmailId = "e1", Limit = 2 });
        Assert.Equal(2, pg.Data.Count);
        Assert.True(pg.HasMore);
        Assert.Equal("cur2", pg.NextCursor);
        Assert.Equal(2026, pg.Data[0].OccurredAt.Year);
        var q = m.Requests[0].Query;
        Assert.Contains("email_id=e1", q);
        Assert.Contains("limit=2", q);
        Assert.DoesNotContain("cursor", q);
    }

    [Fact]
    public async Task EventsIterateFollowsCursors()
    {
        using var m = new MockServer(Page(new[] { "a", "b" }, "c2"), Page(new[] { "c" }, null));
        using var c = m.Client();
        var ids = new List<string>();
        await foreach (var e in c.Events.IterateAsync(new ListEventsParams { Limit = 2 }))
        {
            ids.Add(e.Id);
        }

        Assert.Equal(new[] { "a", "b", "c" }, ids);
        Assert.Equal(2, m.Requests.Count);
        Assert.Contains("cursor=c2", m.Requests[1].Query);
    }

    [Fact]
    public async Task EventsIterateIsLazy()
    {
        using var m = new MockServer(Page(new[] { "a", "b" }, "c2"), Page(new[] { "c" }, null));
        using var c = m.Client();
        await foreach (var e in c.Events.IterateAsync())
        {
            break;
        }

        Assert.Single(m.Requests);
    }

    [Fact]
    public async Task EventsIterateStopsOnError()
    {
        using var m = new MockServer(Err(403, "insufficient_scope", "no"));
        using var c = m.Client();
        await Assert.ThrowsAsync<PermissionDeniedException>(async () =>
        {
            await foreach (var e in c.Events.IterateAsync())
            {
            }
        });
    }

    [Fact]
    public async Task TemplateSendBody()
    {
        using var m = new MockServer(Ok(202, new { id = "e1" }));
        using var c = m.Client();
        await c.Emails.SendAsync(new SendEmailRequest
        {
            From = "a@x.test",
            To = new[] { "b@y.test" },
            TemplateId = "t1",
            TemplateData = new TemplateData { FirstName = "Asha", Fields = new Dictionary<string, object?> { ["seats"] = 3 } },
        });

        // The API refuses a subject beside template_id, so none may be sent, not even an empty one.
        Assert.Equal("{\"from\":\"a@x.test\",\"to\":[\"b@y.test\"],\"template_id\":\"t1\",\"template_data\":{\"first_name\":\"Asha\",\"fields\":{\"seats\":3}}}", m.Requests[0].Body);
    }

    [Fact]
    public async Task AttachmentsAreBase64()
    {
        using var m = new MockServer(Ok(202, new { id = "e1" }));
        using var c = m.Client();
        await c.Emails.SendAsync(new SendEmailRequest
        {
            From = "a@x.test",
            To = new[] { "b@y.test" },
            Subject = "s",
            Html = "<img src=\"cid:logo\">",
            Attachments = new[] { new Attachment { Filename = "a.txt", Content = Encoding.UTF8.GetBytes("hello"), ContentType = "text/plain", ContentId = "logo" } },
        });
        Assert.Contains("\"attachments\":[{\"filename\":\"a.txt\",\"content\":\"aGVsbG8=\",\"content_type\":\"text/plain\",\"content_id\":\"logo\"}]", m.Requests[0].Body);
    }

    [Fact]
    public async Task Usage()
    {
        using var m = new MockServer(Ok(200, new { period_start = "2026-01-01T00:00:00Z", monthly_quota = 1000, remaining = 990, credit_balance = 40 }), Ok(200, new { remaining = 5 }));
        using var c = m.Client();
        var u = await c.Usage.GetAsync();
        Assert.Equal(990, u.Remaining);
        Assert.Equal(40, u.CreditBalance);
        Assert.Equal(2026, u.PeriodStart.Year);
        Assert.Equal("/v1/usage", m.Requests[0].Path);
        Assert.Equal(0, (await c.Usage.GetAsync()).CreditBalance); // an older server does not send it
    }

    [Fact]
    public async Task Domains()
    {
        var rec = new { purpose = "spf", type = "TXT", name = "a.test", value = "v=spf1", status = "pending", last_checked_at = (string?)null, problem_code = "not_found" };
        using var m = new MockServer(
            Ok(200, new[] { rec }),
            Ok(200, new { id = "d1", name = "a.test", status = "pending", dns_records = new[] { rec } }),
            Ok(201, new { id = "d2" }));
        using var c = m.Client();
        var recs = await c.Domains.DnsAsync("d1");
        Assert.Equal("not_found", recs[0].ProblemCode);
        Assert.Null(recs[0].LastCheckedAt);
        Assert.Equal("/v1/domains/d1/dns", m.Requests[0].Path);
        var d = await c.Domains.GetAsync("d1");
        Assert.Single(d.DnsRecords!);
        var created = await c.Domains.CreateAsync("b.test");
        Assert.Equal("d2", created.Id);
        Assert.Equal("{\"name\":\"b.test\"}", m.Requests[2].Body);
        Assert.False(m.Requests[2].Headers.ContainsKey("Idempotency-Key"));
    }

    [Fact]
    public async Task WebhooksCreate()
    {
        using var m = new MockServer(Ok(201, new { id = "w1", signing_secret = "whsec_x", created_at = "2026-01-01T00:00:00Z" }));
        using var c = m.Client();
        var w = await c.Webhooks.CreateAsync(new CreateWebhookRequest { Url = "https://h.test/hook" });
        Assert.Equal("whsec_x", w.SigningSecret);
        Assert.Equal("{\"url\":\"https://h.test/hook\"}", m.Requests[0].Body);
        Assert.Equal("/v1/webhooks", m.Requests[0].Path);
    }

    [Fact]
    public async Task PathSegmentsAreEscaped()
    {
        using var m = new MockServer(Ok(200, new { id = "x" }));
        using var c = m.Client();
        await c.Emails.GetAsync("a b/c");
        Assert.Equal("/v1/emails/a%20b%2Fc", m.Requests[0].Path);
    }
}
