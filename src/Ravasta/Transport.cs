using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ravasta;

internal sealed record Call(HttpMethod Method, string Path, IReadOnlyDictionary<string, string>? Query = null,
    object? Body = null, string? IdempotencyKey = null, bool Repeatable = false);

internal sealed record RawResponse(string Body, bool Replayed);

internal sealed class Transport
{
    internal static readonly TimeSpan BackoffBase = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan BackoffCap = TimeSpan.FromSeconds(8);
    internal static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60); // a longer wait is reported, not slept through

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _apiKey; // never logged or included in errors
    private readonly string _baseUrl;
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly int _maxRetries;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleep;

    internal Transport(string apiKey, string baseUrl, HttpClient http, TimeSpan timeout, int maxRetries,
        Func<TimeSpan, CancellationToken, Task>? sleep)
    {
        _apiKey = apiKey;
        _baseUrl = baseUrl;
        _http = http;
        _timeout = timeout;
        _maxRetries = maxRetries;
        _sleep = sleep ?? Task.Delay;
    }

    internal static string NewIdempotencyKey()
    {
        var bytes = new byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return "ravasta-dotnet-" + Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Sends the request and decodes the envelope's "data" member.</summary>
    internal async Task<T> DoAsync<T>(Call call, CancellationToken ct, Action<RawResponse, T>? after = null)
    {
        var raw = await SendAsync(call, ct).ConfigureAwait(false);
        using var doc = Parse(raw.Body);
        if (!doc.RootElement.TryGetProperty("data", out var data))
        {
            throw new ApiException(200, "unexpected_response", "the response had no data member");
        }

        var value = data.Deserialize<T>(Json) ?? throw new ApiException(200, "unexpected_response", "the response data was empty");
        after?.Invoke(raw, value);
        return value;
    }

    internal static JsonDocument Parse(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new ApiException(200, "unexpected_response", "the response was not JSON");
        }
    }

    /// <summary>Runs the request with retries and returns the 2xx answer.</summary>
    internal async Task<RawResponse> SendAsync(Call call, CancellationToken ct)
    {
        byte[]? payload = call.Body is null ? null : JsonSerializer.SerializeToUtf8Bytes(call.Body, Json);
        for (var attempt = 0; ; attempt++)
        {
            RavastaException error;
            TimeSpan wait = TimeSpan.Zero;
            bool retry;
            try
            {
                return await AttemptAsync(call, payload, ct).ConfigureAwait(false);
            }
            catch (ApiException e)
            {
                error = e;
                // A 429 was refused before it ran, so any request may repeat.
                retry = (e.Status == 429 && (e.RetryAfter ?? TimeSpan.Zero) <= MaxRetryAfter) || (e.Status >= 500 && call.Repeatable);
                wait = e.RetryAfter ?? TimeSpan.Zero;
            }
            catch (ConnectionException e)
            {
                error = e;
                retry = call.Repeatable;
            }

            if (!retry || attempt >= _maxRetries)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }

            if (wait <= TimeSpan.Zero)
            {
                wait = Backoff(attempt);
            }

            await _sleep(wait, ct).ConfigureAwait(false);
        }
    }

    private async Task<RawResponse> AttemptAsync(Call call, byte[]? payload, CancellationToken ct)
    {
        var url = _baseUrl + "/v1" + call.Path;
        if (call.Query is { Count: > 0 })
        {
            url += "?" + string.Join("&", call.Query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        }

        using var req = new HttpRequestMessage(call.Method, url);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
        req.Headers.TryAddWithoutValidation("User-Agent", "ravasta-dotnet/" + RavastaClient.Version);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (payload is not null)
        {
            req.Content = new ByteArrayContent(payload);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        if (!string.IsNullOrEmpty(call.IdempotencyKey))
        {
            req.Headers.TryAddWithoutValidation("Idempotency-Key", call.IdempotencyKey);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        int status;
        string body;
        string? requestIdHeader;
        string? retryAfterHeader;
        bool replayed;
        try
        {
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            status = (int)resp.StatusCode;
            body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            requestIdHeader = Header(resp, "X-Request-Id");
            retryAfterHeader = Header(resp, "Retry-After");
            replayed = Header(resp, "Idempotent-Replayed") == "true";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            throw new ConnectionException($"request timed out after {_timeout.TotalSeconds:0.##}s", e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException)
        {
            throw new ConnectionException("connection failed: " + Redact(e.Message), e);
        }

        if (status is >= 200 and < 300)
        {
            return new RawResponse(body, replayed);
        }

        throw ParseError(status, body, requestIdHeader, retryAfterHeader);
    }

    private static string? Header(HttpResponseMessage resp, string name) =>
        resp.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    private string Redact(string text) => string.IsNullOrEmpty(_apiKey) ? text : text.Replace(_apiKey, "***", StringComparison.Ordinal);

    private static ApiException ParseError(int status, string body, string? requestIdHeader, string? retryAfterHeader)
    {
        var code = "unexpected_response";
        var message = ((System.Net.HttpStatusCode)status).ToString();
        var requestId = requestIdHeader;
        string? resourceId = null;
        var details = new List<FieldError>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var err)
                && err.ValueKind == JsonValueKind.Object
                && Str(err, "code") is { Length: > 0 } c)
            {
                code = c;
                message = Str(err, "message") ?? message;
                requestId = Str(err, "request_id") is { Length: > 0 } r ? r : requestId;
                resourceId = Str(err, "resource_id");
                if (err.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in d.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
                    {
                        details.Add(new FieldError(Str(item, "field") ?? "", Str(item, "message") ?? ""));
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Not the envelope (a proxy's HTML page): keep unexpected_response.
        }

        TimeSpan? retryAfter = null;
        if (int.TryParse(retryAfterHeader, out var secs) && secs > 0)
        {
            retryAfter = TimeSpan.FromSeconds(secs);
        }

        return ApiException.Create(status, code, message, requestId, details, resourceId, retryAfter);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Exponential with full jitter, so clients that failed together do not retry together.</summary>
    internal static TimeSpan Backoff(int attempt)
    {
        var ceiling = Math.Min(BackoffCap.TotalSeconds, BackoffBase.TotalSeconds * Math.Pow(2, Math.Min(attempt, 30)));
        return TimeSpan.FromSeconds(Random.Shared.NextDouble() * ceiling);
    }
}
