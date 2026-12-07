using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ESEvents.Infrastructure.Persistence.Chat;

public sealed class ChatAttachmentCleanupProcessor(IServiceScopeFactory scopes,
    ILogger<ChatAttachmentCleanupProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<IChatAttachmentRepository>();
                var storage = scope.ServiceProvider.GetRequiredService<IChatAttachmentStorage>();
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var ids = await repository.GetExpiredIdsAsync(DateTime.UtcNow, 100, stoppingToken);
                var failed = false;
                foreach (var id in ids)
                {
                    try
                    {
                        await work.ExecuteInTransactionAsync(async ct =>
                        {
                            var attachment = await repository.GetForUpdateAsync(id, ct);
                            if (attachment is null || attachment.ExpiresAtUtc > DateTime.UtcNow) return;
                            await storage.DeleteAsync(attachment.StorageKey, ct);
                            repository.Remove(attachment);
                            await work.SaveChangesAsync(ct);
                        }, stoppingToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed = true;
                        logger.LogError(exception, "Could not delete expired attachment {AttachmentId}; will retry.", id);
                    }
                }
                if (ids.Count == 100 && !failed) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError(exception, "Attachment cleanup failed; expired objects will be retried."); }
            try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
