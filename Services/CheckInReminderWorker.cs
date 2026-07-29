using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class CheckInReminderWorker(IServiceScopeFactory scopes, ILogger<CheckInReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ScheduleAsync(stoppingToken); }
            catch (Exception exception) { logger.LogError(exception, "Check-in reminder scheduling failed"); }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }

    private async Task ScheduleAsync(CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var now = DateTimeOffset.UtcNow;
        var candidates = await (
            from member in db.GroupMembers
            join settings in db.AppSettings on member.GroupId equals settings.GroupId
            where settings.EnableNotifications &&
                  (member.LastCheckInAt == null ||
                   member.LastCheckInAt < now.AddMinutes(-settings.CheckInIntervalMinutes))
            select new { member.UserId, member.GroupId, settings.CheckInIntervalMinutes })
            .ToListAsync(token);

        foreach (var candidate in candidates)
        {
            var since = now.AddMinutes(-Math.Max(15, candidate.CheckInIntervalMinutes / 2));
            var exists = await db.Notifications.AnyAsync(item => item.UserId == candidate.UserId &&
                item.Type == "check_in_reminder" && item.CreatedAt >= since, token);
            if (exists) continue;
            db.Notifications.Add(new Notification
            {
                Id = Guid.NewGuid(), UserId = candidate.UserId, Type = "check_in_reminder",
                Title = "Đến giờ check-in rồi nè", Body = "Tap một mood thôi, nhanh như chớp ⚡",
                CreatedAt = now, PushStatus = "pending", PushAvailableAt = now,
                DataJson = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
                    { ["groupId"] = candidate.GroupId.ToString() })
            });
        }
        await db.SaveChangesAsync(token);
    }
}
