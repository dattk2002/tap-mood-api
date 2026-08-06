using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;

namespace TapMood.Api.Services;

public sealed class ChatVideoUploadCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<ChatVideoUploadCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanupAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Unable to clean expired chat video uploads.");
            }
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    private async Task CleanupAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var now = DateTimeOffset.UtcNow;
        var expired = await db.ChatVideoUploadSessions
            .Where(item => item.ExpiresAt <= now || item.Status == "cancelled")
            .Take(100)
            .ToListAsync(cancellationToken);
        foreach (var session in expired)
        {
            if (session.Status != "enqueued")
            {
                try
                {
                    File.Delete(session.Path);
                }
                catch
                {
                }
            }
        }
        db.ChatVideoUploadSessions.RemoveRange(expired);
        if (expired.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
    }
}
