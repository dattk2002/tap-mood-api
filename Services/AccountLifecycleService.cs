using Microsoft.EntityFrameworkCore;
using TapMood.Api.Contracts;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class AccountLifecycleService(IConfiguration configuration)
{
    public RetentionPolicyDto Policy => new(
        Math.Clamp(configuration.GetValue("Retention:AccountDeletionGraceDays", 30), 1, 90),
        Math.Clamp(configuration.GetValue("Retention:AuditLogDays", 365), 30, 2555),
        Math.Clamp(configuration.GetValue("Retention:ResolvedReportDays", 365), 30, 2555),
        Math.Clamp(configuration.GetValue("Retention:RevokedSessionDays", 30), 1, 365),
        Math.Clamp(configuration.GetValue("Retention:ConsumedOtpHours", 24), 1, 168));

    public async Task<AccountDeletionDto> ScheduleDeletionAsync(
        User user, TapMoodDbContext db, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        user.DeletedAt = now;
        user.DeletionScheduledFor = now.AddDays(Policy.AccountDeletionGraceDays);
        user.TokenVersion++;
        var sessions = await db.RefreshSessions
            .Where(item => item.UserId == user.Id && item.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions) session.RevokedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return new(now, user.DeletionScheduledFor.Value);
    }

    public async Task RestoreAsync(
        User user, TapMoodDbContext db, CancellationToken cancellationToken)
    {
        if (user.PurgedAt is not null ||
            user.DeletionScheduledFor is null ||
            user.DeletionScheduledFor <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("Account can no longer be restored.");
        user.DeletedAt = null;
        user.DeletionScheduledFor = null;
        user.TokenVersion++;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RunRetentionAsync(
        TapMoodDbContext db, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var users = await db.Users.Where(user =>
                user.DeletedAt != null && user.PurgedAt == null &&
                user.DeletionScheduledFor <= now)
            .ToListAsync(cancellationToken);
        foreach (var user in users)
            await PurgeUserAsync(user, db, now, cancellationToken);

        var policy = Policy;
        db.AuditLogs.RemoveRange(db.AuditLogs.Where(item =>
            item.CreatedAt < now.AddDays(-policy.AuditLogDays)));
        db.ContentReports.RemoveRange(db.ContentReports.Where(item =>
            item.Status != "open" && item.ResolvedAt < now.AddDays(-policy.ResolvedReportDays)));
        db.RefreshSessions.RemoveRange(db.RefreshSessions.Where(item =>
            item.RevokedAt < now.AddDays(-policy.RevokedSessionDays) ||
            item.ExpiresAt < now.AddDays(-policy.RevokedSessionDays)));
        db.PhoneOtpChallenges.RemoveRange(db.PhoneOtpChallenges.Where(item =>
            item.ConsumedAt != null && item.ConsumedAt < now.AddHours(-policy.ConsumedOtpHours)));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task PurgeUserAsync(
        User user,
        TapMoodDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var ownedGroups = await db.Groups.Where(group => group.OwnerUserId == user.Id)
            .ToListAsync(cancellationToken);
        foreach (var group in ownedGroups)
        {
            var successor = await db.GroupMembers
                .Where(item => item.GroupId == group.Id && item.UserId != user.Id)
                .OrderBy(item => item.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (successor is not null)
            {
                group.OwnerUserId = successor.UserId;
                var ownerRoleId = await db.GroupRoles
                    .Where(role => role.GroupId == group.Id && role.IsLeader)
                    .Select(role => (Guid?)role.Id).FirstOrDefaultAsync(cancellationToken);
                successor.RoleId = ownerRoleId;
            }
            else
            {
                db.Groups.Remove(group);
            }
        }

        db.CheckInReactions.RemoveRange(db.CheckInReactions.Where(item => item.UserId == user.Id));
        db.CheckInComments.RemoveRange(db.CheckInComments.Where(item => item.UserId == user.Id));
        db.CheckIns.RemoveRange(db.CheckIns.Where(item => item.UserId == user.Id));
        db.ChatMessageReads.RemoveRange(db.ChatMessageReads.Where(item => item.UserId == user.Id));
        db.ChatReactions.RemoveRange(db.ChatReactions.Where(item => item.UserId == user.Id));
        db.ChatMessagePins.RemoveRange(db.ChatMessagePins.Where(item => item.UserId == user.Id));
        db.ChatMessageHidden.RemoveRange(db.ChatMessageHidden.Where(item => item.UserId == user.Id));
        db.ChatMessages.RemoveRange(db.ChatMessages.Where(item =>
            item.UserId == user.Id || item.RecipientUserId == user.Id));
        db.GroupMembers.RemoveRange(db.GroupMembers.Where(item => item.UserId == user.Id));
        db.Notifications.RemoveRange(db.Notifications.Where(item => item.UserId == user.Id));
        db.MoodSyncMessages.RemoveRange(db.MoodSyncMessages.Where(item => item.UserId == user.Id));
        db.UserBlocks.RemoveRange(db.UserBlocks.Where(item =>
            item.BlockerUserId == user.Id || item.BlockedUserId == user.Id));
        db.RefreshSessions.RemoveRange(db.RefreshSessions.Where(item => item.UserId == user.Id));

        user.DisplayName = "Deleted user";
        user.Email = $"deleted-{user.Id:N}@deleted.tapmood.local";
        user.Username = null;
        user.PhoneNumber = null;
        user.GoogleSubject = null;
        user.PasswordHash = "-";
        user.AuthProvider = "deleted";
        user.AvatarUrl = null;
        user.AvatarPublicId = null;
        user.Bio = null;
        user.City = null;
        user.CountryCode = null;
        user.Pronouns = null;
        user.DateOfBirth = null;
        user.PurgedAt = now;
        user.DeletionScheduledFor = null;
    }
}

public sealed class AccountRetentionWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<AccountRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
                var lifecycle = scope.ServiceProvider.GetRequiredService<AccountLifecycleService>();
                await lifecycle.RunRetentionAsync(db, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Account retention cleanup failed.");
            }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
