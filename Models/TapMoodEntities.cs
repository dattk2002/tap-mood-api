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
    public string? AvatarPublicId { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public string AuthProvider { get; set; } = "password";
    public string? GoogleSubject { get; set; }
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
    public string? StatusNote { get; set; }
    public string ActivityStatus { get; set; } = "online";
    public DateTimeOffset? ActivityStatusExpiresAt { get; set; }
    public DateTimeOffset? LastActiveAt { get; set; }
    public bool DarkMode { get; set; }
    public int TokenVersion { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? DeletionScheduledFor { get; set; }
    public DateTimeOffset? PurgedAt { get; set; }
    public bool IsSystem { get; set; }
}

public sealed class RefreshSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedBySessionId { get; set; }
    public string? UserAgent { get; set; }
    public User? User { get; set; }
}

public sealed class PhoneOtpChallenge
{
    public Guid Id { get; set; }
    public string PhoneNumber { get; set; } = string.Empty;
    public string CodeHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public int FailedAttempts { get; set; }
}

public sealed class GroupBan
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public Guid BannedByUserId { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class UserBlock
{
    public Guid Id { get; set; }
    public Guid BlockerUserId { get; set; }
    public Guid BlockedUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ContentReport
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid ReporterUserId { get; set; }
    public Guid? ReportedUserId { get; set; }
    public string TargetType { get; set; } = string.Empty;
    public Guid? TargetId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? Details { get; set; }
    public string Status { get; set; } = "open";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
}

public sealed class AuditLog
{
    public Guid Id { get; set; }
    public Guid? GroupId { get; set; }
    public Guid ActorUserId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public Guid? TargetId { get; set; }
    public string? MetadataJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChatMediaJobEntity
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public Guid? RecipientUserId { get; set; }
    public Guid? ReplyToMessageId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Status { get; set; } = "queued";
    public string Stage { get; set; } = "optimizing";
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public Guid? ResultMessageId { get; set; }
    public List<ChatMediaJobFileEntity> Files { get; set; } = [];
}

public sealed class ChatMediaJobFileEntity
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public string Path { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long Length { get; set; }
    public ChatMediaJobEntity? Job { get; set; }
}

public sealed class ChatVideoUploadSession
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public Guid? RecipientUserId { get; set; }
    public Guid? ReplyToMessageId { get; set; }
    public Guid? JobId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Status { get; set; } = "active";
    public long TotalBytes { get; set; }
    public long UploadedBytes { get; set; }
    public int ChunkSizeBytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class Group
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int ExpectedMemberCount { get; set; }
    public string? AvatarUrl { get; set; }
    public string? AvatarPublicId { get; set; }
    public string AvatarPreset { get; set; } = "violet";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid OwnerUserId { get; set; }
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
    public bool EnableNotifications { get; set; } = true;
    public bool SharePreciseLocation { get; set; }

    public Group? Group { get; set; }
    public User? User { get; set; }
    public GroupRole? Role { get; set; }
    public List<GroupMemberRole> Roles { get; set; } = [];
}

public sealed class GroupMemberRole
{
    public Guid GroupMemberId { get; set; }
    public Guid RoleId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public Guid? AssignedByUserId { get; set; }

    public GroupMember? GroupMember { get; set; }
    public GroupRole? Role { get; set; }
}

public sealed class GroupRole
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = "#FF7A3D";
    public bool IsLeader { get; set; }
    public bool IsSystem { get; set; }
    public int Position { get; set; }
    public string? IconEmoji { get; set; }
    public string? IconUrl { get; set; }
    public string? IconPublicId { get; set; }

    public Group? Group { get; set; }
    public List<GroupMemberRole> Members { get; set; } = [];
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
    public string? CloudinaryPublicId { get; set; }
    public string? CloudinaryResourceType { get; set; }
    public string MediaStatus { get; set; } = "ready";
    public int? MediaWidth { get; set; }
    public int? MediaHeight { get; set; }
    public long? MediaDurationMs { get; set; }
    public long? MediaBytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? Note { get; set; }
    public string SlotTime { get; set; } = "12:00";
    public string SlotTimeZone { get; set; } = "UTC";
    public DateTimeOffset? DeletedAt { get; set; }

    public Group? Group { get; set; }
    public User? User { get; set; }
}

public sealed class CheckInShare
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid CheckInId { get; set; }
    public Guid SharedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public CheckIn? CheckIn { get; set; }
    public User? SharedByUser { get; set; }
}

public sealed class CheckInShareReaction
{
    public Guid Id { get; set; }
    public Guid ShareId { get; set; }
    public Guid UserId { get; set; }
    public string Emoji { get; set; } = string.Empty;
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
    public string Type { get; set; } = "new_message";
    public string? DataJson { get; set; }
    public string PushStatus { get; set; } = "pending";
    public int PushAttempts { get; set; }
    public DateTimeOffset PushAvailableAt { get; set; }
    public DateTimeOffset? PushLeaseExpiresAt { get; set; }
    public string? PushLeaseOwner { get; set; }
    public string? PushError { get; set; }
}

public sealed class DevicePushToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Token { get; set; } = string.Empty;
    public string Platform { get; set; } = "unknown";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

public sealed class NotificationPreference
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public bool CheckInReminder { get; set; } = true;
    public bool MemberCheckIn { get; set; } = true;
    public bool NewMessage { get; set; } = true;
    public bool MentionReply { get; set; } = true;
    public bool Invite { get; set; } = true;
    public bool MoodSyncComplete { get; set; } = true;
    public TimeOnly? QuietHoursStart { get; set; }
    public TimeOnly? QuietHoursEnd { get; set; }
}

public sealed class Conversation
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public string Type { get; set; } = "group";
    public string? DirectKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Group? Group { get; set; }
    public List<ConversationParticipant> Participants { get; set; } = [];
}

public sealed class ConversationParticipant
{
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset JoinedAt { get; set; }

    public Conversation? Conversation { get; set; }
    public User? User { get; set; }
}

public sealed class ChatMessage
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public Guid? RecipientUserId { get; set; }
    public Guid? ConversationId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? SystemKey { get; set; }
    public string? SystemDataJson { get; set; }
    public Guid? ReplyToMessageId { get; set; }
    public Guid? ReferencedCheckInId { get; set; }
    public bool IsRecalled { get; set; }
    public bool IsAiGenerated { get; set; }
    public Guid? AiRequestedByUserId { get; set; }
    public string? AiModel { get; set; }
    public string? AiRequestId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public User? User { get; set; }
    public User? RecipientUser { get; set; }
    public Conversation? Conversation { get; set; }
}

public sealed class ChatMention
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string TargetType { get; set; } = string.Empty;
    public Guid? TargetUserId { get; set; }
    public string Label { get; set; } = string.Empty;
    public int Start { get; set; }
    public int Length { get; set; }
    public ChatMessage? Message { get; set; }
}

public sealed class ChatTheme
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid? UserAId { get; set; }
    public Guid? UserBId { get; set; }
    public string ThemeKey { get; set; } = "tapmood";
    public string QuickEmoji { get; set; } = "👍";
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
    public string Status { get; set; } = "ready";
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? DurationMs { get; set; }
    public string? PreviewUrl { get; set; }
    public string? Provider { get; set; }
    public string? ProviderMediaId { get; set; }
    public DateTimeOffset? ProviderMetadataRefreshedAt { get; set; }
    public ChatMessage? Message { get; set; }
}

public sealed class PendingMediaUpload
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string PublicId { get; set; } = string.Empty;
    public string ResourceType { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? DurationMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CommittedAt { get; set; }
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
    public string CheckInSlotTimes { get; set; } = "08:00,12:00,18:00";
    public bool SharePreciseLocation { get; set; }
    public bool EnableNotifications { get; set; }
    public bool AutoGenerateMoodSync { get; set; }
    public string DailyVlogMergeTime { get; set; } = "22:00";

    public Group? Group { get; set; }
}
