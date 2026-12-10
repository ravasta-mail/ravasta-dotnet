# Ravasta for .NET

.NET client for the Ravasta developer API (`/v1`, API-key authenticated). Targets
`net8.0`, async, no dependencies beyond the framework (`HttpClient`,
`System.Text.Json`, `System.Security.Cryptography`).

```
dotnet add package Ravasta
```

## Quick start

```csharp
using Ravasta;

using var client = new RavastaClient(Environment.GetEnvironmentVariable("RAVASTA_API_KEY")!);
// optional: new RavastaClientOptions { BaseUrl, Timeout, MaxRetries, HttpClient, Handler }

var receipt = await client.Emails.SendAsync(new SendEmailRequest
{
    From = "Shop <orders@shop.example>",
    To = new[] { "ann@example.org" },
    Subject = "Your order",
    Text = "Thanks!",
}, idempotencyKey: "order-42");
```

The base URL is the host only (`http://localhost:8090`); the client adds `/v1`.
Every call takes an optional `CancellationToken`. Timestamps are `DateTimeOffset`.

A template send gives `TemplateId` (and `TemplateData`) and leaves `Subject`,
`Html` and `Text` null. Attachments take the file's bytes (`Attachment.Content`),
which are base64-encoded for you.

## Surface

| Call | Endpoint |
| --- | --- |
| `Emails.SendAsync`, `Emails.SendBatchAsync`, `Emails.GetAsync` | `POST /v1/emails`, `POST /v1/emails/batch`, `GET /v1/emails/{id}` |
| `Events.ListAsync`, `Events.IterateAsync` | `GET /v1/events` |
| `Usage.GetAsync` | `GET /v1/usage` (includes `CreditBalance`) |
| `Domains.CreateAsync`, `Domains.GetAsync`, `Domains.DnsAsync` | `POST /v1/domains`, `GET /v1/domains/{id}`, `.../dns` |
| `Webhooks.CreateAsync` | `POST /v1/webhooks` |
| `WebhookSignature.Verify`, `WebhookSignature.Sign` | signature helpers |

The API has no domain list or webhook list on `/v1`, so the SDK has none.

## Idempotency and retries

Sends always carry an `Idempotency-Key` (yours, or a random `ravasta-dotnet-...`
one), reused on every retry; `EmailReceipt.Replayed` is true for a stored answer.
Requests are repeated up to `MaxRetries` (default 2) times with exponential
backoff and full jitter on: 429 (waiting `Retry-After`; if it exceeds 60 s the
error is thrown instead), 5xx and network errors for GETs and sends.
`Domains.CreateAsync` and `Webhooks.CreateAsync` are not repeated after a 5xx or
network error, because the API cannot de-duplicate them; a 429 is always safe to
repeat. Redirects are not followed. If you pass your own `HttpClient`, turn its
redirects off yourself.

## Errors

All errors derive from `RavastaException`. Non-2xx answers throw `ApiException`
(`Status`, `Code`, `Message`, `RequestId`, `Details`, `ResourceId`, `RetryAfter`),
one subclass per status: `BadRequestException` (400), `AuthenticationException`
(401), `PermissionDeniedException` (403), `NotFoundException` (404),
`ConflictException` (409), `ValidationException` (422), `RateLimitException`
(429), `ServerException` (5xx). Transport failures and timeouts are
`ConnectionException`. A cancelled token throws `OperationCanceledException`.
The API key never appears in errors or in `client.ToString()`.

```csharp
try { await client.Emails.SendAsync(request); }
catch (ValidationException e)
{
    foreach (var d in e.Details) Console.WriteLine($"{d.Field}: {d.Message}");
}
```

## Pagination

```csharp
await foreach (var e in client.Events.IterateAsync(new ListEventsParams { EmailId = id }))
    Console.WriteLine(e.Type);
```

`Events.ListAsync` returns one page (`Data`, `HasMore`, `NextCursor`).

## Verifying webhooks

Use the raw request body, not re-encoded JSON:

```csharp
WebhookSignature.Verify(secret,
    Request.Headers[WebhookSignature.HeaderTimestamp],
    Request.Headers[WebhookSignature.HeaderSignature],
    rawBodyBytes);
// throws WebhookSignatureException, or WebhookStaleException (more than 5 minutes off)
```

## Tests and smoke run

No .NET install is needed; run the tests in Docker (from this directory, Git Bash):

```
MSYS_NO_PATHCONV=1 docker run --rm -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  -v "$PWD:/work" -v ravasta-sdk-dotnet-cache:/root/.nuget/packages -w /work \
  mcr.microsoft.com/dotnet/sdk:8.0 dotnet test
```

The tests run against a real local HTTP server and inject the retry sleep, so they
do not wait. Live smoke: set `RAVASTA_API_KEY` (and `RAVASTA_BASE_URL`), then
`dotnet run --project examples/Smoke`.
