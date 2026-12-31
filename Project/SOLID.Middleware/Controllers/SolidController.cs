using Microsoft.AspNetCore.Mvc;
using SOLID.Middleware.Data;
using SOLID.Middleware.Models;
using System.Text.Json;
using System.Globalization;

namespace SOLID.Middleware.Controllers;

[ApiController]
public class SolidController : ControllerBase
{
    private static readonly SolidDatabase _db = new();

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

    private IActionResult? ValidateResourceName(string? resourceName, bool disallowSubs = false)
    {
        if (string.IsNullOrWhiteSpace(resourceName))
            return null;

        string trimmed = resourceName.Trim();

        if (trimmed.Contains('/'))
        {
            return BadRequest(new
            {
                error = "'resource-name' cannot contain '/'."
            });
        }

        if (disallowSubs && string.Equals(trimmed, "subs", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                error = "'resource-name' cannot be 'subs' for a data-record."
            });
        }

        return null;
    }

    // =========================================================================
    // RAIZ: /api/solid
    // =========================================================================

    /// <summary>Discovery em todo o middleware.</summary>
    /// <remarks>Exige o header solid-discovery: application, channel, data-record ou subscription. Não existe "Get all".</remarks>
    /// <response code="200">Lista de caminhos.</response>
    /// <response code="400">Header em falta ou inválido.</response>
    [ProducesResponseType(typeof(List<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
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

    /// <summary>Cria uma application.</summary>
    /// <remarks>
    /// Se resource-name faltar ou já existir, é gerado um nome único.
    ///
    ///     { "res-type": "application", "resource-name": "app2", "resource-desc": "Exemplo" }
    /// </remarks>
    /// <response code="201">Application criada.</response>
    /// <response code="400">res-type ou resource-name inválido.</response>
    [ProducesResponseType(typeof(SolidApplication), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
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

        if (ValidateResourceName(app.ResourceName) is { } nameError)
            return nameError;

        var created = _db.CreateApplication(app);
        return Created($"/api/solid/{created.ResourceName}", created);
    }

    // =========================================================================
    // NÍVEL 1: /api/solid/{appName}  (Application)
    // =========================================================================

    /// <summary>Obtém uma application ou faz discovery dentro dela.</summary>
    /// <remarks>Com o header solid-discovery (channel, data-record ou subscription) devolve uma lista de caminhos.</remarks>
    /// <response code="200">A application, ou a lista de caminhos.</response>
    /// <response code="400">Valor de solid-discovery inválido.</response>
    /// <response code="404">A application não existe.</response>
    [ProducesResponseType(typeof(SolidApplication), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

    /// <summary>Atualiza uma application.</summary>
    /// <remarks>
    ///     { "res-type": "application", "resource-name": "app2", "resource-desc": "Nova descrição" }
    /// </remarks>
    /// <response code="200">Application atualizada.</response>
    /// <response code="400">res-type ou resource-name inválido.</response>
    /// <response code="404">A application não existe.</response>
    [ProducesResponseType(typeof(SolidApplication), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

        if (ValidateResourceName(app.ResourceName) is { } nameError)
            return nameError;

        var updated = _db.UpdateApplication(appName, app);
        if (updated == null)
            return NotFound(new { error = $"Application '{appName}' not found." });

        return Ok(updated);
    }

    /// <summary>Apaga uma application e tudo o que ela contém.</summary>
    /// <response code="204">Apagada.</response>
    /// <response code="404">A application não existe.</response>
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

    /// <summary>Cria um channel numa application.</summary>
    /// <remarks>
    ///     { "res-type": "channel", "resource-name": "channel2", "resource-desc": "Exemplo" }
    /// </remarks>
    /// <response code="201">Channel criado.</response>
    /// <response code="400">res-type ou resource-name inválido.</response>
    /// <response code="404">A application não existe.</response>
    [ProducesResponseType(typeof(SolidChannel), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

        if (ValidateResourceName(channel.ResourceName) is { } nameError)
            return nameError;

        if (_db.GetApplication(appName) == null)
            return NotFound(new { error = $"Parent application '{appName}' not found." });

        var created = _db.CreateChannel(appName, channel);
        return Created($"/api/solid/{appName}/{created!.ResourceName}", created);
    }

    /// <summary>Obtém um channel ou faz discovery dentro dele.</summary>
    /// <remarks>Com o header solid-discovery (data-record ou subscription) devolve uma lista de caminhos.</remarks>
    /// <response code="200">O channel, ou a lista de caminhos.</response>
    /// <response code="400">Valor de solid-discovery inválido.</response>
    /// <response code="404">O channel não existe.</response>
    [ProducesResponseType(typeof(SolidChannel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

    /// <summary>Atualiza um channel.</summary>
    /// <remarks>
    ///     { "res-type": "channel", "resource-name": "channel2", "resource-desc": "Nova descrição" }
    /// </remarks>
    /// <response code="200">Channel atualizado.</response>
    /// <response code="400">res-type ou resource-name inválido.</response>
    /// <response code="404">O channel não existe.</response>
    [ProducesResponseType(typeof(SolidChannel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

        if (ValidateResourceName(channel.ResourceName) is { } nameError)
            return nameError;

        var updated = _db.UpdateChannel(appName, channelName, channel);
        if (updated == null)
            return NotFound(new { error = $"Channel '{channelName}' not found in application '{appName}'." });

        return Ok(updated);
    }

    /// <summary>Apaga um channel e os seus data-records e subscriptions.</summary>
    /// <response code="204">Apagado.</response>
    /// <response code="404">O channel não existe.</response>
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

    /// <summary>Cria um data-record ou uma subscription num canal.</summary>
    /// <remarks>
    /// O recurso criado depende da propriedade res-type.
    ///
    /// Data-record:
    ///
    ///     { "res-type": "data-record", "resource-name": "dr2", "content-type": "text/plain", "content": "42", "dt-expiration": "" }
    ///
    /// Subscription (evt: 1 = criação, 2 = eliminação):
    ///
    ///     { "res-type": "subscription", "resource-name": "sub2", "evt": 1, "endpoint": "mqtt://localhost:1883", "dt-expiration": "" }
    /// </remarks>
    /// <response code="201">Recurso criado; devolve a representação completa.</response>
    /// <response code="400">res-type, resource-name, evt, endpoint ou dt-expiration inválidos.</response>
    /// <response code="404">O canal não existe.</response>
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

                if (ValidateResourceName(record.ResourceName, disallowSubs: true) is { } drNameError)
                    return drNameError;

                if (!TryNormalizeExpiration(record.DtExpiration, out var recordExp))
                    return BadRequest(new { error = "'dt-expiration' must be an ISO 8601 date-time." });
                record.DtExpiration = recordExp;

                var created = _db.CreateDataRecord(appName, channelName, record)!;
                await NotifySubscribersAsync(appName, channelName, created, 1, "creation");
                return Created($"{basePath}/{created.ResourceName}", created);
            }

            var sub = body.Deserialize<SolidSubscription>()!;

            if (ValidateResourceName(sub.ResourceName) is { } subNameError)
                return subNameError;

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

    /// <summary>Obtém um data-record.</summary>
    /// <remarks>Com o header solid-discovery devolve uma lista vazia.</remarks>
    /// <response code="200">O data-record, ou uma lista vazia.</response>
    /// <response code="400">Valor de solid-discovery inválido.</response>
    /// <response code="404">O data-record não existe.</response>
    [ProducesResponseType(typeof(SolidDataRecord), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [HttpGet("/api/solid/{appName}/{channelName}/{drName}")]
    public IActionResult GetDataRecord(
        string appName, string channelName, string drName,
        [FromHeader(Name = "solid-discovery")] string? solidDiscovery = null)
    {
        var dr = _db.GetDataRecord(appName, channelName, drName);
        if (dr == null)
            return NotFound(new { error = $"Data-record '{drName}' not found in '{appName}/{channelName}'." });

        if (TryGetDiscoveryType(solidDiscovery, out _, out var errorResult))
            return errorResult ?? Ok(Array.Empty<string>());

        return Ok(dr);
    }

    /// <summary>Apaga um data-record e notifica as subscriptions de eliminação.</summary>
    /// <response code="204">Apagado.</response>
    /// <response code="404">O data-record não existe.</response>
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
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

    private Task NotifySubscribersAsync(
        string appName, string channelName, SolidDataRecord dataRecord,
        int eventType, string eventName) =>
        SOLID.Middleware.Services.NotificationService.NotifyAsync(
            _db, _logger, appName, channelName, dataRecord, eventType, eventName);

    // =========================================================================
    // NÍVEL 3: /api/solid/{appName}/{channelName}/subs/...  (Subscription)
    // =========================================================================

    /// <summary>Obtém uma subscription.</summary>
    /// <remarks>Com o header solid-discovery devolve uma lista vazia.</remarks>
    /// <response code="200">A subscription, ou uma lista vazia.</response>
    /// <response code="400">Valor de solid-discovery inválido.</response>
    /// <response code="404">A subscription não existe.</response>
    [ProducesResponseType(typeof(SolidSubscription), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [HttpGet("/api/solid/{appName}/{channelName}/subs/{subName}")]
    public IActionResult GetSubscription(
        string appName, string channelName, string subName,
        [FromHeader(Name = "solid-discovery")] string? solidDiscovery = null)
    {
        var sub = _db.GetSubscription(appName, channelName, subName);
        if (sub == null)
            return NotFound(new { error = $"Subscription '{subName}' not found in '{appName}/{channelName}/subs'." });

        if (TryGetDiscoveryType(solidDiscovery, out _, out var errorResult))
            return errorResult ?? Ok(Array.Empty<string>());

        return Ok(sub);
    }

    /// <summary>Apaga uma subscription.</summary>
    /// <response code="204">Apagada.</response>
    /// <response code="404">A subscription não existe.</response>
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [HttpDelete("/api/solid/{appName}/{channelName}/subs/{subName}")]
    public IActionResult DeleteSubscription(string appName, string channelName, string subName)
    {
        if (!_db.DeleteSubscription(appName, channelName, subName))
            return NotFound(new { error = $"Subscription '{subName}' not found in '{appName}/{channelName}/subs'." });

        return NoContent();
    }
}