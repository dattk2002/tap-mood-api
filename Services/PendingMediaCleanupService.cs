using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;

namespace TapMood.Api.Services;

public sealed class PendingMediaCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<PendingMediaCleanupService> logger,
    IConfiguration configuration) : BackgroundService
{
    private readonly TimeSpan _retention = TimeSpan.FromHours(
        int.TryParse(configuration["Media:PendingRetentionHours"], out var hours) ? hours : 24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
                var cloudinary = scope.ServiceProvider.GetRequiredService<CloudinaryMediaService>();
                var cutoff = DateTimeOffset.UtcNow - _retention;
                var expired = await db.PendingMediaUploads
                    .Where(item => item.CommittedAt == null && item.CreatedAt < cutoff)
                    .Take(100)
                    .ToListAsync(stoppingToken);
                foreach (var item in expired)
                {
                    await cloudinary.DeleteAsync(item.PublicId, item.ResourceType, stoppingToken);
                    db.PendingMediaUploads.Remove(item);
                }
                var committed = await db.PendingMediaUploads
                    .Where(item => item.CommittedAt != null && item.CommittedAt < cutoff)
                    .Take(500)
                    .ToListAsync(stoppingToken);
                db.PendingMediaUploads.RemoveRange(committed);
                if (expired.Count > 0 || committed.Count > 0)
                    await db.SaveChangesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception error)
            {
                logger.LogError(error, "Pending media cleanup failed.");
            }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
