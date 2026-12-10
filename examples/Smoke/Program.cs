// Sends one email against a running API.
//
//   RAVASTA_API_KEY=... RAVASTA_BASE_URL=http://localhost:8090 \
//   RAVASTA_FROM=orders@shop.test RAVASTA_TO=ann@example.org dotnet run --project examples/Smoke
using Ravasta;

var key = Environment.GetEnvironmentVariable("RAVASTA_API_KEY");
if (string.IsNullOrEmpty(key))
{
    Console.Error.WriteLine("set RAVASTA_API_KEY");
    return 2;
}

var options = new RavastaClientOptions();
var baseUrl = Environment.GetEnvironmentVariable("RAVASTA_BASE_URL");
if (!string.IsNullOrEmpty(baseUrl))
{
    options.BaseUrl = baseUrl;
}

using var client = new RavastaClient(key, options);
try
{
    var receipt = await client.Emails.SendAsync(new SendEmailRequest
    {
        From = Environment.GetEnvironmentVariable("RAVASTA_FROM") ?? "orders@shop.test",
        To = new[] { Environment.GetEnvironmentVariable("RAVASTA_TO") ?? "ann@example.org" },
        Subject = "Ravasta .NET SDK smoke test",
        Text = "It works.",
    });
    Console.WriteLine($"queued {receipt.Id}");
    return 0;
}
catch (RavastaException e)
{
    Console.Error.WriteLine($"send failed: {e.Message}");
    return 1;
}
