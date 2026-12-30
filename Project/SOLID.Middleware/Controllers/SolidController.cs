/*
 * Projeto: SOLID - Service-Oriented Layer for Interoperable Data
 * Ficheiro: SolidController.cs
 * Autor: Gabriel
 * Descrição: Controlador RESTful com operações CRUD e Discovery para os recursos
 *            'application' e 'channel', com parâmetros expostos no Swagger.
 */

using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Json;
using SOLID.Middleware.Data;
using SOLID.Middleware.Models;
using System.Text.Json;
using MQTTnet;
using System.Globalization;

namespace SOLID.Middleware.Controllers;

[ApiController]
public class SolidController : ControllerBase
{
    private static readonly SolidDatabase _db = new();
    private static readonly HttpClient NotificationClient = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };
    private static readonly HashSet<string> ValidResourceTypes = new()
    {
        "application", "channel", "data-record", "subscription"
    };
    private readonly ILogger<SolidController> _logger;

    public SolidController(ILogger<SolidController> logger)
    {
        _logger = logger;
    }

    private bool TryGetDiscoveryType(string? headerValue, out string? discoveryType, out IActionResult? errorResult)
    {
        discoveryType = null;
        errorResult = null;

        if (string.IsNullOrWhiteSpace(headerValue))
            return false;

        string value = headerValue.Trim();
        if (!ValidResourceTypes.Contains(value))
        {
            errorResult = BadRequest(new
            {
                error = $"Invalid solid-discovery value '{value}'. Allowed: application, channel, data-record, subscription."
            });
            return true;
        }

        discoveryType = value;
        return true;
    }

    // =========================================================================
    // RAIZ: /api/solid
    // =========================================================================

    [HttpGet("/api/solid")]
    public IActionResult DiscoverAtRoot([FromHeader(Name = "solid-discovery")] string? solidDiscovery = null)
    {
        if (!TryGetDiscoveryType(solidDiscovery, out var discoveryType, out var errorResult))
        {
            return BadRequest(new
            {
                error = "Generic 'Get all' is not supported. Include the 'solid-discovery' HTTP header."
            });
        }

        if (errorResult != null)
            return errorResult;

        return Ok(_db.DiscoverFromRoot(discoveryType!));
    }

    [HttpPost("/api/solid")]
    public IActionResult CreateApplication([FromBody] SolidApplication? app)
    {
        if (app == null || app.ResType != "application")
        {
            return BadRequest(new
            {
                error = "The 'res-type' property is mandatory and must be 'application'."
            });
        }

        var created = _db.CreateApplication(app);
        return Created($"/api/solid/{created.ResourceName}", created);
    }

    // =========================================================================
    // NÍVEL 1: /api/solid/{appName}  (Application)
    // =========================================================================

    [HttpGet("/api/solid/{appName}")]
    public IActionResult GetOrDiscoverApplication(
        string appName,
        [FromHeader(Name = "solid-discovery")] string? solidDiscovery = null)
    {
        var app = _db.GetApplication(appName);
        if (app == null)
            return NotFound(new { error = $"Application '{appName}' not found." });

        if (TryGetDiscoveryType(solidDiscovery, out var discoveryType, out var errorResult))
        {
            if (errorResult != null)
                return errorResult;

            return Ok(_db.DiscoverFromApplication(appName, discoveryType!));
        }

        return Ok(app);
    }

    [HttpPut("/api/solid/{appName}")]
    public IActionResult UpdateApplication(string appName, [FromBody] SolidApplication? app)
    {
        if (app == null || app.ResType != "application")
        {
            return BadRequest(new
            {
                error = "The 'res-type' property is mandatory and must be 'application'."
            });
        }

        var updated = _db.UpdateApplication(appName, app);
        if (updated == null)
            return NotFound(new { error = $"Application '{appName}' not found." });

        return Ok(updated);
    }

    [HttpDelete("/api/solid/{appName}")]
    public IActionResult DeleteApplication(string appName)
    {
        if (!_db.DeleteApplication(appName))
            return NotFound(new { error = $"Application '{appName}' not found." });

        return NoContent();
    }

    // =========================================================================
    // NÍVEL 2: /api/solid/{appName}/{channelName}  (Channel)
    // =========================================================================

    [HttpPost("/api/solid/{appName}")]
    public IActionResult CreateChannel(string appName, [FromBody] SolidChannel? channel)
    {
        if (channel == null || channel.ResType != "channel")
        {
            return BadRequest(new
            {
                error = "The 'res-type' property is mandatory and must be 'channel'."
            });
        }

        if (_db.GetApplication(appName) == null)
            return NotFound(new { error = $"Parent application '{appName}' not found." });

        var created = _db.CreateChannel(appName, channel);
        return Created($"/api/solid/{appName}/{created!.ResourceName}", created);
    }

    [HttpGet("/api/solid/{appName}/{channelName}")]
    public IActionResult GetOrDiscoverChannel(
        string appName,
        string channelName,
        [FromHeader(Name = "solid-discovery")] string? solidDiscovery = null)
    {
        var channel = _db.GetChannel(appName, channelName);
        if (channel == null)
            return NotFound(new { error = $"Channel '{channelName}' not found in application '{appName}'." });

        if (TryGetDiscoveryType(solidDiscovery, out var discoveryType, out var errorResult))
        {
            if (errorResult != null)
                return errorResult;

            return Ok(_db.DiscoverFromChannel(appName, channelName, discoveryType!));
        }

        return Ok(channel);
    }

    [HttpPut("/api/solid/{appName}/{channelName}")]
    public IActionResult UpdateChannel(string appName, string channelName, [FromBody] SolidChannel? channel)
    {
        if (channel == null || channel.ResType != "channel")
        {
            return BadRequest(new
            {
                error = "The 'res-type' property is mandatory and must be 'channel'."
            });
        }

        var updated = _db.UpdateChannel(appName, channelName, channel);
        if (updated == null)
            return NotFound(new { error = $"Channel '{channelName}' not found in application '{appName}'." });

        return Ok(updated);
    }

    [HttpDelete("/api/solid/{appName}/{channelName}")]
    public IActionResult DeleteChannel(string appName, string channelName)
    {
        if (!_db.DeleteChannel(appName, channelName))
            return NotFound(new { error = $"Channel '{channelName}' not found in application '{appName}'." });

        return NoContent();
    }

    // =========================================================================
    // NÍVEL 3: /api/solid/{appName}/{channelName}/{drName}  (Data-Record)
    // =========================================================================

    [HttpPost("/api/solid/{appName}/{channelName}")]
    public async Task<IActionResult> CreateInChannel(string appName, string channelName, [FromBody] JsonElement body)
    {
        string? resType = body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("res-type", out var t)
            && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        if (resType is not ("data-record" or "subscription"))
            return BadRequest(new { error = "'res-type' must be 'data-record' or 'subscription'." });

        if (_db.GetChannel(appName, channelName) == null)
            return NotFound(new { error = $"Channel '{channelName}' not found." });

        string basePath = $"/api/solid/{appName}/{channelName}";

        try
        {
            if (resType == "data-record")
            {
                var record = body.Deserialize<SolidDataRecord>()!;

                if (!TryNormalizeExpiration(record.DtExpiration, out var recordExp))
                    return BadRequest(new { error = "'dt-expiration' must be an ISO 8601 date-time." });
                record.DtExpiration = recordExp;

                var created = _db.CreateDataRecord(appName, channelName, record)!;
                await NotifySubscribersAsync(appName, channelName, created, 1, "creation");
                return Created($"{basePath}/{created.ResourceName}", created);
            }

            var sub = body.Deserialize<SolidSubscription>()!;
            if (sub.Evt is not (1 or 2))
                return BadRequest(new { error = "'evt' must be 1 (creation) or 2 (deletion)." });
            if (string.IsNullOrWhiteSpace(sub.Endpoint))
                return BadRequest(new { error = "'endpoint' is mandatory." });

            if (!TryNormalizeExpiration(sub.DtExpiration, out var subExp))
                return BadRequest(new { error = "'dt-expiration' must be an ISO 8601 date-time." });
            sub.DtExpiration = subExp;

            var createdSub = _db.CreateSubscription(appName, channelName, sub)!;
            return Created($"{basePath}/subs/{createdSub.ResourceName}", createdSub);
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "Invalid property type in request body." });
        }
    }

    [HttpGet("/api/solid/{appName}/{channelName}/{drName}")]
    public IActionResult GetDataRecord(string appName, string channelName, string drName)
    {
        var dr = _db.GetDataRecord(appName, channelName, drName);
        if (dr == null)
            return NotFound(new { error = $"Data-record '{drName}' not found in '{appName}/{channelName}'." });

        return Ok(dr);
    }

    [HttpDelete("/api/solid/{appName}/{channelName}/{drName}")]
    public async Task<IActionResult> DeleteDataRecord(string appName, string channelName, string drName)
    {
        var dataRecord = _db.GetDataRecord(appName, channelName, drName);
        if (dataRecord == null)
            return NotFound(new { error = $"Data-record '{drName}' not found in '{appName}/{channelName}'." });

        if (!_db.DeleteDataRecord(appName, channelName, drName))
            return NotFound(new { error = $"Data-record '{drName}' not found in '{appName}/{channelName}'." });

        await NotifySubscribersAsync(appName, channelName, dataRecord, 2, "deletion");

        return NoContent();
    }

    private static bool TryNormalizeExpiration(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return true;

        string[] formats = { "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" };
        if (!DateTimeOffset.TryParseExact(value, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
            return false;

        normalized = date.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        return true;
    }

    private async Task NotifySubscribersAsync(
     string appName, string channelName, SolidDataRecord dataRecord,
     int eventType, string eventName)
    {
        var notification = new SolidNotification
        {
            Event = eventName,
            ResourcePath = $"/api/solid/{appName}/{channelName}/{dataRecord.ResourceName}",
            DataRecord = dataRecord
        };

        foreach (var sub in _db.GetActiveSubscriptions(appName, channelName, eventType))
        {
            try
            {
                if (sub.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    sub.Endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    using var response = await NotificationClient.PostAsJsonAsync(sub.Endpoint, notification);
                    response.EnsureSuccessStatusCode();
                    continue;
                }

                var broker = new Uri(sub.Endpoint.Contains("://") ? sub.Endpoint : $"mqtt://{sub.Endpoint}");
                using var client = new MqttClientFactory().CreateMqttClient();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

                var options = new MqttClientOptionsBuilder()
                    .WithTcpServer(broker.Host, broker.Port > 0 ? broker.Port : 1883)
                    .Build();
                await client.ConnectAsync(options, timeout.Token);

                var message = new MqttApplicationMessageBuilder()
                    .WithTopic($"api/solid/{appName}/{channelName}")
                    .WithPayload(JsonSerializer.Serialize(notification))
                    .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build();
                await client.PublishAsync(message, timeout.Token);
                await client.DisconnectAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Falha ao notificar {Sub} em {Endpoint}", sub.ResourceName, sub.Endpoint);
            }
        }
    }
    // =========================================================================
    // NÍVEL 3: /api/solid/{appName}/{channelName}/subs/...  (Subscription)
    // =========================================================================

    [HttpGet("/api/solid/{appName}/{channelName}/subs/{subName}")]
    public IActionResult GetSubscription(string appName, string channelName, string subName)
    {
        var sub = _db.GetSubscription(appName, channelName, subName);
        if (sub == null)
            return NotFound(new { error = $"Subscription '{subName}' not found in '{appName}/{channelName}/subs'." });

        return Ok(sub);
    }

    [HttpDelete("/api/solid/{appName}/{channelName}/subs/{subName}")]
    public IActionResult DeleteSubscription(string appName, string channelName, string subName)
    {
        if (!_db.DeleteSubscription(appName, channelName, subName))
            return NotFound(new { error = $"Subscription '{subName}' not found in '{appName}/{channelName}/subs'." });

        return NoContent();
    }

}