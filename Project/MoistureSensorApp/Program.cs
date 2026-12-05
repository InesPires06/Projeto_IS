using System.Globalization;
using System.Net.Http.Json;

const string applicationName = "moisture-sensor";
const string channelName = "soil-moisture";

var baseUrl = Environment.GetEnvironmentVariable("SOLID_BASE_URL") ?? "http://localhost:8765";
using var httpClient = new HttpClient { BaseAddress = new Uri(baseUrl) };
using var cancellation = new CancellationTokenSource();

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

await EnsureResourceAsync(
    httpClient,
    $"/api/solid/{applicationName}",
    "/api/solid",
    new Dictionary<string, string>
    {
        ["res-type"] = "application",
        ["resource-name"] = applicationName,
        ["resource-desc"] = "Soil moisture sensor application"
    },
    cancellation.Token);

await EnsureResourceAsync(
    httpClient,
    $"/api/solid/{applicationName}/{channelName}",
    $"/api/solid/{applicationName}",
    new Dictionary<string, string>
    {
        ["res-type"] = "channel",
        ["resource-name"] = channelName,
        ["resource-desc"] = "Soil moisture measurements"
    },
    cancellation.Token);

Console.WriteLine($"Publishing soil moisture measurements to {baseUrl}/api/solid/{applicationName}/{channelName}.");

using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
try
{
    while (await timer.WaitForNextTickAsync(cancellation.Token))
    {
        var humidity = Random.Shared.Next(0, 101);
        using var response = await httpClient.PostAsJsonAsync(
            $"/api/solid/{applicationName}/{channelName}",
            new Dictionary<string, string>
            {
                ["res-type"] = "data-record",
                ["resource-name"] = "measurement",
                ["content-type"] = "text/plain",
                ["content"] = humidity.ToString(CultureInfo.InvariantCulture)
            },
            cancellation.Token);
        response.EnsureSuccessStatusCode();
        Console.WriteLine($"{DateTimeOffset.Now:T} - Humidity: {humidity}%");
    }
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
}

static async Task EnsureResourceAsync(
    HttpClient client,
    string resourcePath,
    string parentPath,
    object resource,
    CancellationToken cancellationToken)
{
    using var getResponse = await client.GetAsync(resourcePath, cancellationToken);
    if (getResponse.StatusCode != System.Net.HttpStatusCode.NotFound)
    {
        getResponse.EnsureSuccessStatusCode();
        return;
    }

    using var createResponse = await client.PostAsJsonAsync(parentPath, resource, cancellationToken);
    createResponse.EnsureSuccessStatusCode();

    using var verifyResponse = await client.GetAsync(resourcePath, cancellationToken);
    verifyResponse.EnsureSuccessStatusCode();
}
