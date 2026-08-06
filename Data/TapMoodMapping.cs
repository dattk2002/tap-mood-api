using TapMood.Api.Contracts;
using TapMood.Api.Models;

namespace TapMood.Api.Data;

public static class TapMoodMapping
{
    public static UserDto ToDto(this User user) =>
        new(user.Id, user.DisplayName, user.Email, user.Initial, user.AvatarUrl, user.ShareLocationOnVlogMap,
            user.Username, user.DateOfBirth, user.Pronouns, user.PhoneNumber, user.PhoneVerified, user.Bio,
            user.TimeZone, user.Language, user.City, user.CountryCode, user.AvatarPreset, IsProfileComplete(user), user.HideActiveStatus, user.LastActiveAt, user.DarkMode,
            user.ActivityStatusExpiresAt.HasValue && user.ActivityStatusExpiresAt <= DateTimeOffset.UtcNow ? null : user.StatusNote,
            user.ActivityStatus,
            user.ActivityStatusExpiresAt <= DateTimeOffset.UtcNow ? null : user.ActivityStatusExpiresAt);

    private static bool IsProfileComplete(User user) =>
        !string.IsNullOrWhiteSpace(user.Username) && user.DisplayName.Length is >= 5 and <= 20 && user.DateOfBirth.HasValue &&
        !string.IsNullOrWhiteSpace(user.Pronouns) && !string.IsNullOrWhiteSpace(user.PhoneNumber) &&
        !string.IsNullOrWhiteSpace(user.Bio) && !string.IsNullOrWhiteSpace(user.TimeZone) &&
        !string.IsNullOrWhiteSpace(user.Language) && !string.IsNullOrWhiteSpace(user.City) &&
        !string.IsNullOrWhiteSpace(user.CountryCode) &&
        (!string.IsNullOrWhiteSpace(user.AvatarUrl) || !string.IsNullOrWhiteSpace(user.AvatarPreset));

    public static GroupDto ToDto(this Group group, int checkedInTodayCount, int memberCount = 0) =>
        new(
            group.Id,
            group.Name,
            group.Description,
            group.ExpectedMemberCount,
            checkedInTodayCount,
            group.CreatedAt,
            group.OwnerUserId,
            group.AvatarUrl,
            group.AvatarPreset,
            memberCount);

    public static MemberStatusDto ToDto(this GroupMember member, Guid currentUserId) =>
        new(
            member.Id,
            member.GroupId,
            member.UserId,
            string.IsNullOrWhiteSpace(member.Nickname) ? member.User?.DisplayName ?? string.Empty : member.Nickname,
            member.Nickname,
            Age(member.User?.DateOfBirth),
            member.StatusText,
            member.Mood,
            member.UserId == currentUserId,
            member.User?.AvatarUrl,
            member.LastCheckInAt,
            member.HasCheckedInToday,
            member.RoleId,
            member.Role?.Name,
            member.Role?.Color,
            member.User?.Username,
            member.Roles
                .Where(item => item.Role is not null)
                .OrderBy(item => item.Role!.Position)
                .Select(item => new MemberRoleDto(
                    item.Role!.Id, item.Role.Name, item.Role.Color,
                    item.Role.IsLeader, item.Role.IsSystem, item.Role.Position,
                    item.Role.IconEmoji, item.Role.IconUrl))
                .ToList(),
            member.User?.StatusNote,
            member.User?.ActivityStatus ?? "online",
            member.User?.ActivityStatusExpiresAt,
            member.User is not null && member.User.ActivityStatus != "invisible" && !member.User.HideActiveStatus && member.User.LastActiveAt.HasValue && DateTimeOffset.UtcNow - member.User.LastActiveAt.Value < TimeSpan.FromMinutes(2),
            member.User is not null && member.User.ActivityStatus != "invisible" && !member.User.HideActiveStatus
                ? member.User.LastActiveAt
                : null,
            member.User?.AvatarPreset,
            member.User is not null && member.User.ActivityStatus != "invisible" && !member.User.HideActiveStatus);

    private static int? Age(DateOnly? birthDate)
    {
        if (!birthDate.HasValue) return null;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var age = today.Year - birthDate.Value.Year;
        if (birthDate.Value > today.AddYears(-age)) age--;
        return age;
    }

    public static CheckInDto ToDto(this CheckIn checkIn) =>
        new(
            checkIn.Id,
            checkIn.GroupId,
            checkIn.UserId,
            checkIn.User?.DisplayName ?? string.Empty,
            checkIn.Mood,
            checkIn.PlaceName,
            checkIn.Latitude,
            checkIn.Longitude,
            checkIn.VideoUrl,
            checkIn.CreatedAt,
            checkIn.Note ?? string.Empty);

    public static NotificationDto ToDto(this Notification notification) =>
        new(notification.Id, notification.Title, notification.Body, notification.IsRead, notification.CreatedAt, notification.Type, notification.DataJson);

    public static ChatMessageDto ToDto(this ChatMessage message, string status = "sent") =>
        new(message.Id, message.GroupId, message.UserId, message.RecipientUserId, message.User?.DisplayName ?? string.Empty, message.Message, status, message.CreatedAt, message.ReplyToMessageId, message.IsRecalled, SenderAvatarUrl: message.User?.AvatarUrl, IsAiGenerated: message.IsAiGenerated, AiModel: message.AiModel, SystemKey: message.SystemKey, SystemDataJson: message.SystemDataJson);

    public static SettingsDto ToDto(this AppSettings settings) =>
        new(settings.CheckInIntervalMinutes, settings.SharePreciseLocation, settings.EnableNotifications,
            settings.AutoGenerateMoodSync, settings.DailyVlogMergeTime,
            settings.CheckInSlotTimes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());
}
