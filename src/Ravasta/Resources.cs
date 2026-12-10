using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Ravasta;

/// <summary>Covers /v1/emails.</summary>
public sealed class EmailsResource
{
    private readonly Transport _t;
    internal EmailsResource(Transport t) => _t = t;

    /// <summary>
    /// Queues one email. Unless <paramref name="idempotencyKey"/> is given, a random key is generated: the API replays
    /// the stored answer for a repeated key, so the automatic retry can never send the message twice.
    /// </summary>
    public Task<EmailReceipt> SendAsync(SendEmailRequest request, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        _t.DoAsync<EmailReceipt>(SendCall("/emails", request, idempotencyKey), cancellationToken, (raw, r) => r.Replayed = raw.Replayed);

    /// <summary>Queues up to 100 emails, all or nothing. One receipt per message is returned, in order.</summary>
    public async Task<IReadOnlyList<EmailReceipt>> SendBatchAsync(IEnumerable<SendEmailRequest> emails, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object> { ["emails"] = emails.ToList() };
        var receipts = await _t.DoAsync<List<EmailReceipt>>(SendCall("/emails/batch", body, idempotencyKey), cancellationToken,
            (raw, r) => r.ForEach(x => x.Replayed = raw.Replayed)).ConfigureAwait(false);
        return receipts;
    }

    private static Call SendCall(string path, object body, string? key) =>
        new(HttpMethod.Post, path, Body: body, IdempotencyKey: string.IsNullOrEmpty(key) ? Transport.NewIdempotencyKey() : key, Repeatable: true);

    /// <summary>Returns an email with the status of each recipient.</summary>
    public Task<Message> GetAsync(string id, CancellationToken cancellationToken = default) =>
        _t.DoAsync<Message>(new Call(HttpMethod.Get, "/emails/" + Uri.EscapeDataString(id), Repeatable: true), cancellationToken);
}

/// <summary>Covers /v1/events.</summary>
public sealed class EventsResource
{
    private readonly Transport _t;
    internal EventsResource(Transport t) => _t = t;

    /// <summary>Fetches one page.</summary>
    public async Task<EventPage> ListAsync(ListEventsParams? parameters = null, CancellationToken cancellationToken = default)
    {
        var query = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(parameters?.EmailId))
        {
            query["email_id"] = parameters.EmailId;
        }

        if (parameters?.Limit is > 0)
        {
            query["limit"] = parameters.Limit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrEmpty(parameters?.Cursor))
        {
            query["cursor"] = parameters.Cursor;
        }

        var raw = await _t.SendAsync(new Call(HttpMethod.Get, "/events", query, Repeatable: true), cancellationToken).ConfigureAwait(false);
        using var doc = Transport.Parse(raw.Body);
        var root = doc.RootElement;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.Deserialize<List<Event>>(Transport.Json)!
            : new List<Event>();
        var hasMore = false;
        string? next = null;
        if (root.TryGetProperty("pagination", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            hasMore = p.TryGetProperty("has_more", out var h) && h.ValueKind == JsonValueKind.True;
            next = p.TryGetProperty("next_cursor", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        }

        return new EventPage { Data = data, HasMore = hasMore, NextCursor = next };
    }

    /// <summary>
    /// Walks every event across pages, fetching lazily. Starts at <c>parameters.Cursor</c> (or the newest event).
    /// An API error ends the iteration by being thrown.
    /// </summary>
    public async IAsyncEnumerable<Event> IterateAsync(ListEventsParams? parameters = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var p = new ListEventsParams { EmailId = parameters?.EmailId, Limit = parameters?.Limit, Cursor = parameters?.Cursor };
        while (true)
        {
            var page = await ListAsync(p, cancellationToken).ConfigureAwait(false);
            foreach (var e in page.Data)
            {
                yield return e;
            }

            if (!page.HasMore || string.IsNullOrEmpty(page.NextCursor))
            {
                yield break;
            }

            p.Cursor = page.NextCursor;
        }
    }
}

/// <summary>Covers /v1/usage.</summary>
public sealed class UsageResource
{
    private readonly Transport _t;
    internal UsageResource(Transport t) => _t = t;

    /// <summary>Returns this month's sending against the quota.</summary>
    public Task<Usage> GetAsync(CancellationToken cancellationToken = default) =>
        _t.DoAsync<Usage>(new Call(HttpMethod.Get, "/usage", Repeatable: true), cancellationToken);
}

/// <summary>Covers /v1/domains.</summary>
public sealed class DomainsResource
{
    private readonly Transport _t;
    internal DomainsResource(Transport t) => _t = t;

    /// <summary>
    /// Registers a sending domain and returns the DNS records to publish. Not retried after a 5xx or a network error:
    /// the API has no idempotency key for it, so a repeat could hit domain_exists.
    /// </summary>
    public Task<Domain> CreateAsync(string name, CancellationToken cancellationToken = default) =>
        _t.DoAsync<Domain>(new Call(HttpMethod.Post, "/domains", Body: new Dictionary<string, string> { ["name"] = name }), cancellationToken);

    /// <summary>Returns a domain with its DNS records.</summary>
    public Task<Domain> GetAsync(string id, CancellationToken cancellationToken = default) =>
        _t.DoAsync<Domain>(new Call(HttpMethod.Get, "/domains/" + Uri.EscapeDataString(id), Repeatable: true), cancellationToken);

    /// <summary>Returns only the records a domain needs.</summary>
    public async Task<IReadOnlyList<DnsRecord>> DnsAsync(string id, CancellationToken cancellationToken = default) =>
        await _t.DoAsync<List<DnsRecord>>(new Call(HttpMethod.Get, "/domains/" + Uri.EscapeDataString(id) + "/dns", Repeatable: true), cancellationToken).ConfigureAwait(false);
}

/// <summary>Covers /v1/webhooks.</summary>
public sealed class WebhooksResource
{
    private readonly Transport _t;
    internal WebhooksResource(Transport t) => _t = t;

    /// <summary>
    /// Registers an endpoint. The returned <see cref="Webhook.SigningSecret"/> is shown once. Like domain creation it is
    /// not retried after a 5xx or network error.
    /// </summary>
    public Task<Webhook> CreateAsync(CreateWebhookRequest request, CancellationToken cancellationToken = default) =>
        _t.DoAsync<Webhook>(new Call(HttpMethod.Post, "/webhooks", Body: request), cancellationToken);
}
