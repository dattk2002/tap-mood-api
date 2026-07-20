namespace TapMood.Api.Models;

public enum MoodType
{
    Neutral,
    Happy,
    Calm,
    Sad,
    Excited,
    Tired,
    Stressed,
    Angry,
    Lonely,
    Grateful
}

public sealed class MoodSyncMessage
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public string Content { get; set; } = string.Empty;
    public bool IsUser { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum DailyLogType
{
    CheckIn,
    Location,
    MoodSync,
    Chat,
    Invite
}

public sealed class User
{
    public Guid Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Initial { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public string AuthProvider { get; set; } = "password";
    public bool ShareLocationOnVlogMap { get; set; } = true;
    public string? Username { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string? Pronouns { get; set; }
    public string? PhoneNumber { get; set; }
    public bool PhoneVerified { get; set; }
    public string? Bio { get; set; }
    public string? TimeZone { get; set; }
    public string? Language { get; set; }
    public string? City { get; set; }
    public string? CountryCode { get; set; }
    public string? AvatarPreset { get; set; }
    public bool HideActiveStatus { get; set; }
    public DateTimeOffset? LastActiveAt { get; set; }
    public bool DarkMode { get; set; }
}

public sealed class Group
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int ExpectedMemberCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class GroupMember
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public string StatusText { get; set; } = string.Empty;
    public MoodType Mood { get; set; }
    public bool IsCurrentUser { get; set; }
    public DateTimeOffset? LastCheckInAt { get; set; }
    public bool HasCheckedInToday { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public Guid? RoleId { get; set; }

    public Group? Group { get; set; }
    public User? User { get; set; }
    public GroupRole? Role { get; set; }
}

public sealed class GroupRole
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = "#FF7A3D";
    public bool IsLeader { get; set; }

    public Group? Group { get; set; }
}

public sealed class RolePermission
{
    public Guid Id { get; set; }
    public Guid RoleId { get; set; }
    public string Resource { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;

    public GroupRole? Role { get; set; }
}

public sealed class GroupEmoji
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Type { get; set; } = "emoji";
}

public sealed class GroupInvite
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public string Token { get; set; } = string.Empty;
    public string EmailOrPhone { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public Guid? AcceptedByUserId { get; set; }

    public Group? Group { get; set; }
}

public sealed class CheckIn
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public MoodType Mood { get; set; }
    public string? PlaceName { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string VideoUrl { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public string? Note { get; set; }

    public Group? Group { get; set; }
    public User? User { get; set; }
}

public sealed class CheckInReaction
{
    public Guid Id { get; set; }
    public Guid CheckInId { get; set; }
    public Guid UserId { get; set; }
    public string Emoji { get; set; } = string.Empty;
}

public sealed class CheckInComment
{
    public Guid Id { get; set; }
    public Guid CheckInId { get; set; }
    public Guid UserId { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public User? User { get; set; }
}

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChatMessage
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public Guid? RecipientUserId { get; set; }
    public string Message { get; set; } = string.Empty;
    public Guid? ReplyToMessageId { get; set; }
    public bool IsRecalled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public User? User { get; set; }
    public User? RecipientUser { get; set; }
}

public sealed class ChatTheme
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid? UserAId { get; set; }
    public Guid? UserBId { get; set; }
    public string ThemeKey { get; set; } = "tapmood";
    public Guid UpdatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ChatMedia
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string PublicId { get; set; } = string.Empty;
    public string MediaType { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public ChatMessage? Message { get; set; }
}

public sealed class ChatReaction
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid UserId { get; set; }
    public string Emoji { get; set; } = string.Empty;
}

public sealed class ChatMessagePin
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChatMessageHidden
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class ChatMessageRead
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset? ReadAt { get; set; }

    public ChatMessage? Message { get; set; }
    public User? User { get; set; }
}

public sealed class AppSettings
{
    public Guid Id { get; set; }
    public Guid? GroupId { get; set; }
    public int CheckInIntervalMinutes { get; set; }
    public bool SharePreciseLocation { get; set; }
    public bool EnableNotifications { get; set; }
    public bool AutoGenerateMoodSync { get; set; }
    public string DailyVlogMergeTime { get; set; } = "22:00";

    public Group? Group { get; set; }
}
