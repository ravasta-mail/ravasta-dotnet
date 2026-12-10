using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Ravasta.Tests;

/// <summary>One scripted answer. <see cref="Drop"/> closes the connection without answering.</summary>
public sealed class Step
{
    public int Status { get; init; } = 200;
    public string Body { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new();
    public bool Drop { get; init; }
}

public sealed record Recorded(string Method, string Path, string Query, Dictionary<string, string> Headers, string Body);

/// <summary>A real HTTP server on a free localhost port that answers from a script (the last step repeats).</summary>
public sealed class MockServer : IDisposable
{
    public const string Key = "ravasta_live_secretkey";

    private readonly HttpListener _listener = new();
    private readonly Step[] _steps;
    private readonly Task _loop;
    private int _next;

    public List<Recorded> Requests { get; } = new();
    public List<TimeSpan> Slept { get; } = new();
    public string BaseUrl { get; }

    public MockServer(params Step[] steps)
    {
        _steps = steps;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        BaseUrl = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _loop = Task.Run(Serve);
    }

    public RavastaClient Client(int? maxRetries = null)
    {
        var o = new RavastaClientOptions
        {
            BaseUrl = BaseUrl,
            Sleep = (d, _) =>
            {
                lock (Slept)
                {
                    Slept.Add(d);
                }

                return Task.CompletedTask;
            },
        };
        if (maxRetries is not null)
        {
            o.MaxRetries = maxRetries.Value;
        }

        return new RavastaClient(Key, o);
    }

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var headers = ctx.Request.Headers.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => ctx.Request.Headers[k]!, StringComparer.OrdinalIgnoreCase);
            Step step;
            lock (Requests)
            {
                Requests.Add(new Recorded(ctx.Request.HttpMethod, ctx.Request.RawUrl!.Split('?')[0], ctx.Request.Url!.Query, headers, body));
                step = _steps[Math.Min(_next++, _steps.Length - 1)];
            }

            if (step.Drop)
            {
                // Promise a body, send part of it, hang up: the client sees a broken connection.
                ctx.Response.ContentLength64 = 100;
                await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("{\"da"));
                await ctx.Response.OutputStream.FlushAsync();
                ctx.Response.Abort();
                continue;
            }

            ctx.Response.StatusCode = step.Status;
            ctx.Response.ContentType = "application/json";
            foreach (var (k, v) in step.Headers)
            {
                ctx.Response.Headers[k] = v;
            }

            var bytes = Encoding.UTF8.GetBytes(step.Body);
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
    }

    public static Step Ok(int status, object data, Dictionary<string, string>? headers = null) =>
        new() { Status = status, Body = JsonSerializer.Serialize(new { data }), Headers = headers ?? new() };

    public static Step Err(int status, string code, string message, Dictionary<string, string>? headers = null)
    {
        var h = new Dictionary<string, string>(headers ?? new());
        return new Step
        {
            Status = status,
            Body = JsonSerializer.Serialize(new { error = new { code, message, request_id = "req_1" } }),
            Headers = h,
        };
    }

    public void Dispose()
    {
        _listener.Close();
        try
        {
            _loop.Wait(1000);
        }
        catch (AggregateException)
        {
        }
    }
}
