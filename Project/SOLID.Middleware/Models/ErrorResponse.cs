using System.Text.Json.Serialization;

namespace SOLID.Middleware.Models;

public class ErrorResponse
{
    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
}