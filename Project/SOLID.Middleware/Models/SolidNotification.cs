using System.Text.Json.Serialization;

namespace SOLID.Middleware.Models;

public class SolidNotification
{
    [JsonPropertyName("event")]
    public string Event { get; set; } = string.Empty;

    [JsonPropertyName("resource-path")]
    public string ResourcePath { get; set; } = string.Empty;

    [JsonPropertyName("data-record")]
    public SolidDataRecord DataRecord { get; set; } = new();
}
