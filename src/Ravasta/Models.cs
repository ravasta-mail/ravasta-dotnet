using System.Text.Json.Serialization;

namespace Ravasta;

/// <summary>The kind of email; streams do not share sending controls.</summary>
public static class Streams
{
    public const string Transactional = "transactional";
    public const string Marketing = "marketing";
    public const string Promotional = "promotional";
}

/// <summary>
/// One message. Give <see cref="Subject"/> with <see cref="Html"/>, <see cref="Text"/> or both;
/// or give <see cref="TemplateId"/> alone (the API refuses the others beside it, so leave them null).
/// </summary>
public sealed class SendEmailRequest
{
    public string From { get; set; } = "";
    public IList<string> To { get; set; } = new List<string>();
    public IList<string>? Cc { get; set; }
    public IList<string>? Bcc { get; set; }
    public IList<string>? ReplyTo { get; set; }
    public string? Subject { get; set; }
    public string? Html { get; set; }
    public string? Text { get; set; }
    public IDictionary<string, string>? Headers { get; set; }
    public IDictionary<string, string>? Tags { get; set; }

    /// <summary>One of <see cref="Streams"/>. Defaults on the server to transactional, or to the template's category.</summary>
    public string? Stream { get; set; }

    public string? TemplateId { get; set; }
    public TemplateData? TemplateData { get; set; }

    /// <summary>Up to 10 files, at most 25 MB together.</summary>
    public IList<Attachment>? Attachments { get; set; }
}

/// <summary>A file sent with a message. <see cref="Content"/> is the file's bytes; it is put in base64 for you.</summary>
public sealed class Attachment
{
    public string Filename { get; set; } = "";
    public byte[] Content { get; set; } = Array.Empty<byte>();

    /// <summary>Worked out from the content when null.</summary>
    public string? ContentType { get; set; }

    /// <summary>Makes the file a picture shown inside the HTML body: <c>&lt;img src="cid:logo"&gt;</c> for "logo".</summary>
    public string? ContentId { get; set; }
}

/// <summary>The values for a template's merge tags. <see cref="Fields"/> values are strings, numbers or booleans.</summary>
public sealed class TemplateData
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }

    /// <summary>Defaults to the first To address.</summary>
    public string? Email { get; set; }

    public IDictionary<string, object?>? Fields { get; set; }
}

/// <summary>What the API returns for an accepted message.</summary>
public sealed class EmailReceipt
{
    public string Id { get; set; } = "";
    public string Status { get; set; } = "";
    public string Stream { get; set; } = "";
    public bool TestMode { get; set; }

    /// <summary>True when the answer is the stored response of an earlier request with the same idempotency key.</summary>
    [JsonIgnore]
    public bool Replayed { get; internal set; }
}

/// <summary>The delivery state of one recipient.</summary>
public sealed class MessageRecipient
{
    public string Email { get; set; } = "";
    public string Type { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? HardBouncedAt { get; set; }
    public DateTimeOffset? SoftBouncedAt { get; set; }
    public DateTimeOffset? ComplainedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? FailedAt { get; set; }
}

/// <summary>A submitted email. The body is never returned.</summary>
public sealed class Message
{
    public string Id { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public string Stream { get; set; } = "";
    public string From { get; set; } = "";
    public string Subject { get; set; } = "";
    public string To { get; set; } = "";
    public int RecipientCount { get; set; }
    public bool TestMode { get; set; }
    public DateTimeOffset SubmittedAt { get; set; }
    public IList<MessageRecipient>? Recipients { get; set; }
}

/// <summary>One entry of the delivery event ledger.</summary>
public sealed class Event
{
    public string Id { get; set; } = "";
    public string EmailId { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Recipient { get; set; }
    public string Stream { get; set; } = "";
    public string? Detail { get; set; }
    public bool TestMode { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>Filters and pages the event ledger. Null or zero values are left out.</summary>
public sealed class ListEventsParams
{
    public string? EmailId { get; set; }

    /// <summary>1 to 100, server default 25.</summary>
    public int? Limit { get; set; }

    public string? Cursor { get; set; }
}

/// <summary>One page of events, newest first.</summary>
public sealed class EventPage
{
    public IReadOnlyList<Event> Data { get; init; } = Array.Empty<Event>();
    public bool HasMore { get; init; }
    public string? NextCursor { get; init; }
}

/// <summary>This month's sending against the quota.</summary>
public sealed class Usage
{
    public DateTimeOffset PeriodStart { get; set; }
    public DateTimeOffset PeriodEnd { get; set; }
    public long EmailsSubmitted { get; set; }
    public long EmailsSent { get; set; }
    public long MonthlyQuota { get; set; }
    public long Remaining { get; set; }

    /// <summary>Prepaid credits that can be spent now; <see cref="Remaining"/> already includes them. 0 from a server that does not send it.</summary>
    public long CreditBalance { get; set; }
}

/// <summary>One record a domain needs, with the result of its last check.</summary>
public sealed class DnsRecord
{
    public string Purpose { get; set; } = "";
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public int? Priority { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string? Problem { get; set; }
    public string? ProblemCode { get; set; }
}

/// <summary>A sending domain.</summary>
public sealed class Domain
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public bool SendingEnabled { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public IList<DnsRecord>? DnsRecords { get; set; }
}

/// <summary>Registers an endpoint. Empty <see cref="EventTypes"/> means all.</summary>
public sealed class CreateWebhookRequest
{
    public string Url { get; set; } = "";
    public string? Description { get; set; }
    public IList<string>? EventTypes { get; set; }
}

/// <summary>An endpoint. <see cref="SigningSecret"/> is present only in the response to creating it; store it then.</summary>
public sealed class Webhook
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string Description { get; set; } = "";
    public IList<string> EventTypes { get; set; } = new List<string>();
    public bool Enabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? LastEventStatus { get; set; }
    public string? SigningSecret { get; set; }
}
