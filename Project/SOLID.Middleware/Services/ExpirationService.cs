using SOLID.Middleware.Data;

namespace SOLID.Middleware.Services;

public class ExpirationService(ILogger<ExpirationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var db = new SolidDatabase();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { db.RemoveExpiredResources(); }
            catch (Exception ex) { logger.LogError(ex, "Erro ao remover recursos expirados"); }
        }
    }
}