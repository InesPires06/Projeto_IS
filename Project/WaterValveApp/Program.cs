using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

const string applicationName = "moisture-sensor";
const string channelName = "soil-moisture";
const string valveApplicationName = "water-valve";

int threshold;
while (true)
{
    Console.Write("Configure the humidity threshold (0-100): ");
    var input = Console.ReadLine();
    if (input is null)
        return;

    if (int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out threshold) &&
        threshold is >= 0 and <= 100)
    {
        break;
    }

    Console.WriteLine("Enter a whole number from 0 to 100.");
}

var baseUrl = Environment.GetEnvironmentVariable("SOLID_BASE_URL") ?? "http://localhost:8765";
var publicEndpoint = Environment.GetEnvironmentVariable("VALVE_PUBLIC_URL")
    ?? "http://localhost:8766/notifications";
var listenUrl = Environment.GetEnvironmentVariable("VALVE_LISTEN_URL")
    ?? "http://0.0.0.0:8766";
var otherDirectory = FindOtherDirectory();
var xmlPath = Path.Combine(otherDirectory, "valve-notifications.xml");
var schemaPath = Path.Combine(otherDirectory, "valve-notifications.xsd");

var schemas = new XmlSchemaSet();
schemas.Add(null, schemaPath);
schemas.Compile();

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(listenUrl);

builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
var persistenceLock = new SemaphoreSlim(1, 1);

app.MapPost("/notifications", async (
    ValveNotification notification,
    ILogger<ValveNotification> logger) =>
{
    try
    {
        await persistenceLock.WaitAsync();
        try
        {
            PersistValidatedNotification(notification, schemas, xmlPath);
        }
        finally
        {
            persistenceLock.Release();
        }

        if (notification.Event == "creation")
        {
            if (!int.TryParse(
                    notification.DataRecord.Content,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var humidity) ||
                humidity is < 0 or > 100)
            {
                return Results.BadRequest(new { error = "Humidity content must be an integer from 0 to 100." });
            }

            var valveState = humidity < threshold ? "ON" : "OFF";
            Console.WriteLine(
                $"Humidity: {humidity}% (threshold: {threshold}%) -> valve {valveState}");
        }

        return Results.Ok();
    }
    catch (XmlSchemaException exception)
    {
        logger.LogWarning(exception, "Rejected a notification that does not match the XML schema.");
        return Results.BadRequest(new { error = "Notification does not match the XML schema." });
    }
    catch (IOException exception)
    {
        logger.LogError(exception, "Could not persist a valve notification.");
        return Results.Problem("Could not persist the notification.");
    }
});

await app.StartAsync();
try
{
    using var httpClient = new HttpClient { BaseAddress = new Uri(baseUrl) };

    await EnsureResourceAsync(
        httpClient,
        $"/api/solid/{valveApplicationName}",
        "/api/solid",
        new Dictionary<string, string>
        {
            ["res-type"] = "application",
            ["resource-name"] = valveApplicationName,
            ["resource-desc"] = "Automatic irrigation water valve application"
        });

    await EnsureResourceAsync(
        httpClient,
        $"/api/solid/{applicationName}",
        "/api/solid",
        new Dictionary<string, string>
        {
            ["res-type"] = "application",
            ["resource-name"] = applicationName,
            ["resource-desc"] = "Soil moisture sensor application"
        });

    await EnsureResourceAsync(
        httpClient,
        $"/api/solid/{applicationName}/{channelName}",
        $"/api/solid/{applicationName}",
        new Dictionary<string, string>
        {
            ["res-type"] = "channel",
            ["resource-name"] = channelName,
            ["resource-desc"] = "Soil moisture measurements"
        });

    var subscriptionPath = $"/api/solid/{applicationName}/{channelName}/subs/water-valve";
    using var existingSubscription = await httpClient.GetAsync(subscriptionPath);
    if (existingSubscription.StatusCode != System.Net.HttpStatusCode.NotFound)
    {
        existingSubscription.EnsureSuccessStatusCode();
        using var deleteResponse = await httpClient.DeleteAsync(subscriptionPath);
        deleteResponse.EnsureSuccessStatusCode();
    }

    using var subscriptionResponse = await httpClient.PostAsJsonAsync(
        $"/api/solid/{applicationName}/{channelName}",
        new Dictionary<string, object>
        {
            ["res-type"] = "subscription",
            ["resource-name"] = "water-valve",
            ["evt"] = 1,
            ["endpoint"] = publicEndpoint
        });
    subscriptionResponse.EnsureSuccessStatusCode();
    Console.WriteLine($"Subscribed to new measurements. XML log: {xmlPath}");
    await app.WaitForShutdownAsync();
}
finally
{
    await app.StopAsync();
}

static async Task EnsureResourceAsync(
    HttpClient client,
    string resourcePath,
    string parentPath,
    object resource)
{
    using var getResponse = await client.GetAsync(resourcePath);
    if (getResponse.StatusCode != System.Net.HttpStatusCode.NotFound)
    {
        getResponse.EnsureSuccessStatusCode();
        return;
    }

    using var createResponse = await client.PostAsJsonAsync(parentPath, resource);
    createResponse.EnsureSuccessStatusCode();

    using var verifyResponse = await client.GetAsync(resourcePath);
    verifyResponse.EnsureSuccessStatusCode();
}

static string FindOtherDirectory()
{
    var searchLocations = new[] { Environment.CurrentDirectory, AppContext.BaseDirectory };
    foreach (var location in searchLocations)
    {
        for (var directory = new DirectoryInfo(location); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SOLID_Solution.slnx")))
            {
                var repositoryDirectory = directory.Parent ?? directory;
                var otherDirectory = Path.Combine(repositoryDirectory.FullName, "other");
                Directory.CreateDirectory(otherDirectory);
                return otherDirectory;
            }
        }
    }

    var outputDirectory = Path.Combine(AppContext.BaseDirectory, "other");
    Directory.CreateDirectory(outputDirectory);
    return outputDirectory;
}

static void PersistValidatedNotification(
    ValveNotification notification,
    XmlSchemaSet schemas,
    string xmlPath)
{
    var document = File.Exists(xmlPath)
        ? XDocument.Load(xmlPath)
        : new XDocument(new XElement("notifications"));

    document.Root!.Add(new XElement(
        "notification",
        new XElement("event", notification.Event),
        new XElement("resource-path", notification.ResourcePath),
        new XElement(
            "data-record",
            new XElement("res-type", notification.DataRecord.ResType),
            new XElement("resource-name", notification.DataRecord.ResourceName),
            new XElement("content-type", notification.DataRecord.ContentType),
            new XElement("content", notification.DataRecord.Content),
            new XElement("dt-creation", notification.DataRecord.DtCreation),
            new XElement("dt-expiration", notification.DataRecord.DtExpiration ?? string.Empty))));

    document.Validate(schemas, (_, args) =>
    {
        throw args.Exception ?? new XmlSchemaException(args.Message);
    });

    var temporaryPath = $"{xmlPath}.{Guid.NewGuid():N}.tmp";
    try
    {
        document.Save(temporaryPath);
        File.Move(temporaryPath, xmlPath, true);
    }
    finally
    {
        if (File.Exists(temporaryPath))
            File.Delete(temporaryPath);
    }
}

sealed class ValveNotification
{
    [JsonPropertyName("event")]
    public string Event { get; set; } = string.Empty;

    [JsonPropertyName("resource-path")]
    public string ResourcePath { get; set; } = string.Empty;

    [JsonPropertyName("data-record")]
    public ValveDataRecord DataRecord { get; set; } = new();
}

sealed class ValveDataRecord
{
    [JsonPropertyName("res-type")]
    public string ResType { get; set; } = string.Empty;

    [JsonPropertyName("resource-name")]
    public string ResourceName { get; set; } = string.Empty;

    [JsonPropertyName("content-type")]
    public string ContentType { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("dt-creation")]
    public string DtCreation { get; set; } = string.Empty;

    [JsonPropertyName("dt-expiration")]
    public string? DtExpiration { get; set; }
}