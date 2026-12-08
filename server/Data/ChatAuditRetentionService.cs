using MySqlConnector;

namespace Palsys.Server.Data;

public sealed class ChatAuditRetentionService(
    IServiceScopeFactory scopeFactory,
    ILogger<ChatAuditRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<PalsDataStore>();
                var deleted = await store.PruneChatAuditDataAsync(stoppingToken);
                if (deleted > 0)
                    logger.LogInformation("Removed {Count} expired chat audit records.", deleted);
            }
            catch (MySqlException exception)
            {
                logger.LogError(exception, "Chat audit retention cleanup failed.");
            }

            await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
        }
    }
}
