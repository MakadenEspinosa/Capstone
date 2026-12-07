using ESEvents.Application.Chat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ESEvents.Infrastructure.Persistence.Chat;

internal sealed class GroupMessageOutboxProcessor(
    IServiceScopeFactory scopes,
    ILogger<GroupMessageOutboxProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var queryScope = scopes.CreateAsyncScope();
                var repository = queryScope.ServiceProvider.GetRequiredService<IGroupMessageDispatchRepository>();
                var now = DateTime.UtcNow;
                await repository.DeleteExpiredReceiptsAsync(now.AddDays(-30), stoppingToken);
                var batch = await repository.GetDueAsync(now, 20, stoppingToken);
                foreach (var message in batch)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IGroupMessageDispatcher>()
                        .ProcessAsync(message.CompanyId, message.GroupId, message.Id, DateTime.UtcNow, stoppingToken);
                }
                if (batch.Count > 0) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Processing queued group messages failed; durable work will be retried.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
