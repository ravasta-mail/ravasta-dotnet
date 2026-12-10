namespace Ravasta;

/// <summary>Options for <see cref="RavastaClient"/>.</summary>
public sealed class RavastaClientOptions
{
    /// <summary>The host only (default https://api.ravasta.com, local http://localhost:8090). The client adds /v1.</summary>
    public string BaseUrl { get; set; } = RavastaClient.DefaultBaseUrl;

    /// <summary>Per-attempt timeout (default 30 seconds).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many times a request may be repeated (default 2, so 3 attempts; 0 turns retries off).</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Your own HttpClient. It is not disposed by the client. Turn its redirects off
    /// (<c>AllowAutoRedirect = false</c>): a redirect would resend the API key. Takes precedence over <see cref="Handler"/>.
    /// </summary>
    public HttpClient? HttpClient { get; set; }

    /// <summary>A message handler to build the HttpClient on (for proxies or tests). Not disposed by the client.</summary>
    public HttpMessageHandler? Handler { get; set; }

    /// <summary>Replaces the wait between retries (tests use it to avoid real sleeping).</summary>
    public Func<TimeSpan, CancellationToken, Task>? Sleep { get; set; }
}

/// <summary>Client for the Ravasta developer API (the /v1 routes, authenticated with an API key). Safe for concurrent use.</summary>
public sealed class RavastaClient : IDisposable
{
    public const string Version = "0.1.0";
    public const string DefaultBaseUrl = "https://api.ravasta.com";

    private readonly HttpClient _ownedHttp;
    private readonly bool _disposeHttp;

    public RavastaClient(string apiKey, RavastaClientOptions? options = null)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new ArgumentException("an API key is required", nameof(apiKey));
        }

        options ??= new RavastaClientOptions();
        HttpClient http;
        if (options.HttpClient is not null)
        {
            http = options.HttpClient;
        }
        else if (options.Handler is not null)
        {
            http = new HttpClient(options.Handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            _disposeHttp = true;
        }
        else
        {
            // Never follow redirects: a redirect would resend the key.
            http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            _disposeHttp = true;
        }

        _ownedHttp = http;
        var transport = new Transport(apiKey, options.BaseUrl.TrimEnd('/'), http, options.Timeout, options.MaxRetries, options.Sleep);
        Emails = new EmailsResource(transport);
        Events = new EventsResource(transport);
        Usage = new UsageResource(transport);
        Domains = new DomainsResource(transport);
        Webhooks = new WebhooksResource(transport);
    }

    public EmailsResource Emails { get; }
    public EventsResource Events { get; }
    public UsageResource Usage { get; }
    public DomainsResource Domains { get; }
    public WebhooksResource Webhooks { get; }

    /// <summary>Keeps the API key out of logs that print a client.</summary>
    public override string ToString() => "Ravasta.RavastaClient { ApiKey = *** }";

    public void Dispose()
    {
        if (_disposeHttp)
        {
            _ownedHttp.Dispose();
        }
    }
}
