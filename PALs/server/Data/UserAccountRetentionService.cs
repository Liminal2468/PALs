using MySqlConnector;

namespace Palsys.Server.Data;

public sealed class UserAccountRetentionService(
    IServiceScopeFactory scopeFactory,
    ILogger<UserAccountRetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<PalsDataStore>();
                var anonymized = await store.AnonymizeExpiredDeletionRequestsAsync(stoppingToken);
                if (anonymized > 0)
                    logger.LogInformation("Anonymized {AccountCount} expired deletion-request account(s).", anonymized);
            }
            catch (MySqlException exception)
            {
                logger.LogError(exception, "Account deletion retention processing failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
