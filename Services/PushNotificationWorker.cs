using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class PushNotificationWorker(
    IServiceScopeFactory scopes,
    IHttpClientFactory clients,
    IConfiguration configuration,
    ILogger<PushNotificationWorker> logger) : BackgroundService
{
    private readonly string _workerId = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await DeliverOneAsync(stoppingToken); }
            catch (Exception exception) { logger.LogError(exception, "Push delivery iteration failed"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task DeliverOneAsync(CancellationToken token)
    {
        var path = configuration["Firebase:ServiceAccountJsonPath"];
        var projectId = configuration["Firebase:ProjectId"];
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(projectId) ||
            path.StartsWith("example-", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var now = DateTimeOffset.UtcNow;
        var id = await db.Notifications.Where(item =>
                (item.PushStatus == "pending" || item.PushStatus == "retry" ||
                 (item.PushStatus == "processing" && item.PushLeaseExpiresAt < now)) &&
                item.PushAvailableAt <= now)
            .OrderBy(item => item.PushAvailableAt).Select(item => (Guid?)item.Id).FirstOrDefaultAsync(token);
        if (id is null) return;

        var claimed = await db.Notifications.Where(item => item.Id == id &&
                (item.PushStatus == "pending" || item.PushStatus == "retry" ||
                 (item.PushStatus == "processing" && item.PushLeaseExpiresAt < now)))
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.PushStatus, "processing")
                .SetProperty(item => item.PushLeaseOwner, _workerId)
                .SetProperty(item => item.PushLeaseExpiresAt, now.AddMinutes(2)), token);
        if (claimed == 0) return;

        var notification = await db.Notifications.SingleAsync(item => item.Id == id, token);
        var preference = await db.NotificationPreferences.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == notification.UserId, token);
        var user = await db.Users.AsNoTracking().SingleAsync(item => item.Id == notification.UserId, token);
        if (preference is not null && (!IsEnabled(preference, notification.Type) || IsQuiet(preference, user.TimeZone, now)))
        {
            notification.PushStatus = IsEnabled(preference, notification.Type) ? "deferred" : "skipped";
            if (notification.PushStatus == "deferred")
            {
                notification.PushStatus = "retry";
                notification.PushAvailableAt = now.AddMinutes(15);
            }
            notification.PushLeaseOwner = null;
            notification.PushLeaseExpiresAt = null;
            await db.SaveChangesAsync(token);
            return;
        }
        var targets = await db.DevicePushTokens.Where(item => item.UserId == notification.UserId).ToListAsync(token);
        if (targets.Count == 0)
        {
            notification.PushStatus = "skipped";
            await db.SaveChangesAsync(token);
            return;
        }

        try
        {
            var language = await db.Users
                .Where(item => item.Id == notification.UserId)
                .Select(item => item.Language)
                .SingleOrDefaultAsync(token);
            var localized = SystemTextCatalog.Notification(
                notification.Type, language);
            #pragma warning disable CS0618
            var credential = GoogleCredential.FromFile(path)
                .CreateScoped("https://www.googleapis.com/auth/firebase.messaging");
            #pragma warning restore CS0618
            var accessToken = await credential.UnderlyingCredential.GetAccessTokenForRequestAsync(cancellationToken: token);
            var client = clients.CreateClient(nameof(PushNotificationWorker));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            foreach (var target in targets)
            {
                var data = string.IsNullOrWhiteSpace(notification.DataJson)
                    ? new Dictionary<string, string>()
                    : JsonSerializer.Deserialize<Dictionary<string, string>>(notification.DataJson) ?? [];
                data["notificationId"] = notification.Id.ToString();
                data["type"] = notification.Type;
                using var response = await client.PostAsJsonAsync(
                    $"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(projectId)}/messages:send",
                    new { message = new { token = target.Token, notification = new { title = localized.Title, body = localized.Body }, data } }, token);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"FCM returned {(int)response.StatusCode}");
            }
            notification.PushStatus = "sent";
            notification.PushError = null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            notification.PushAttempts++;
            notification.PushError = exception.Message[..Math.Min(exception.Message.Length, 1000)];
            notification.PushStatus = notification.PushAttempts >= 5 ? "failed" : "retry";
            notification.PushAvailableAt = now.AddSeconds(Math.Pow(2, notification.PushAttempts) * 15);
        }
        notification.PushLeaseOwner = null;
        notification.PushLeaseExpiresAt = null;
        await db.SaveChangesAsync(token);
    }

    private static bool IsEnabled(NotificationPreference value, string type) => type switch
    {
        "check_in_reminder" => value.CheckInReminder,
        "member_check_in" => value.MemberCheckIn,
        "mention_reply" => value.MentionReply,
        "invite" => value.Invite,
        "mood_sync_complete" => value.MoodSyncComplete,
        _ => value.NewMessage
    };

    private static bool IsQuiet(NotificationPreference value, string? timeZone, DateTimeOffset now)
    {
        if (value.QuietHoursStart is null || value.QuietHoursEnd is null) return false;
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone);
            var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            return value.QuietHoursStart <= value.QuietHoursEnd
                ? local >= value.QuietHoursStart && local < value.QuietHoursEnd
                : local >= value.QuietHoursStart || local < value.QuietHoursEnd;
        }
        catch (TimeZoneNotFoundException) { return false; }
    }
}
