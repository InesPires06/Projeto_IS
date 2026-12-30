using System.Text.Json;
using MQTTnet;
using SOLID.Middleware.Data;
using SOLID.Middleware.Models;

namespace SOLID.Middleware.Services;

public static class NotificationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static async Task NotifyAsync(
        SolidDatabase db, ILogger logger, string appName, string channelName,
        SolidDataRecord dataRecord, int eventType, string eventName)
    {
        var notification = new SolidNotification
        {
            Event = eventName,
            ResourcePath = $"/api/solid/{appName}/{channelName}/{dataRecord.ResourceName}",
            DataRecord = dataRecord
        };

        foreach (var sub in db.GetActiveSubscriptions(appName, channelName, eventType))
        {
            try
            {
                if (sub.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    sub.Endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    using var response = await Http.PostAsJsonAsync(sub.Endpoint, notification);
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
                logger.LogWarning(ex, "Falha ao notificar {Sub} em {Endpoint}", sub.ResourceName, sub.Endpoint);
            }
        }
    }
}