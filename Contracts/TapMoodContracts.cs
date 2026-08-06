using System.ComponentModel.DataAnnotations;
using TapMood.Api.Models;

namespace TapMood.Api.Contracts;

public sealed record HealthResponse(string Status, DateTimeOffset CheckedAt);
public sealed record ErrorResponse(string Code, string Message)
{
    public static ErrorResponse From(string code, string message) => new(code, message);
}

public sealed record ValidationError(string[] Fields, string Message);
public sealed record ValidationErrorResponse(string Code, string Message, ValidationError[] Errors);

public sealed record UserDto(Guid Id, string DisplayName, string Email, string Initial, string? AvatarUrl, bool ShareLocationOnVlogMap,
    string? Username, DateOnly? DateOfBirth, string? Pronouns, string? PhoneNumber, bool PhoneVerified, string? Bio,
    string? TimeZone, string? Language, string? City, string? CountryCode, string? AvatarPreset, bool IsProfileComplete, bool HideActiveStatus, DateTimeOffset? LastActiveAt, bool DarkMode,
    string? StatusNote = null, string ActivityStatus = "online", DateTimeOffset? ActivityStatusExpiresAt = null);
public sealed record AuthResultDto(string Token, UserDto User, string? RefreshToken = null, DateTimeOffset? AccessTokenExpiresAt = null);
public sealed record AvatarUploadDto(string Url);
public sealed record GroupDto(
    Guid Id,
    string Name,
    string? Description,
    int ExpectedMemberCount,
    int CheckedInTodayCount,
    DateTimeOffset CreatedAt,
    Guid OwnerUserId,
    string? AvatarUrl,
    string AvatarPreset,
    int MemberCount);
public sealed record GroupRoleDto(
    Guid Id, string Name, string Color, bool IsOwner, bool IsSystem, int Position,
    IReadOnlyList<string> Permissions, string? IconEmoji = null, string? IconUrl = null);
public sealed record CreateGroupRoleRequest(
    [property: Required, MinLength(2), MaxLength(40)] string Name,
    [property: Required, RegularExpression("^#[0-9A-Fa-f]{6}$")] string Color,
    [property: Required] string[] Permissions,
    [property: MaxLength(16)] string? IconEmoji = null);
public sealed record UpdateGroupRoleRequest(
    [property: Required, MinLength(2), MaxLength(40)] string Name,
    [property: Required, RegularExpression("^#[0-9A-Fa-f]{6}$")] string Color,
    [property: Required] string[] Permissions,
    int Position,
    [property: MaxLength(16)] string? IconEmoji = null);
public sealed record AssignMemberRoleRequest(Guid RoleId);
public sealed record AssignMemberRolesRequest([property: Required] Guid[] RoleIds);
public sealed record MemberRoleDto(
    Guid Id, string Name, string Color, bool IsOwner, bool IsSystem, int Position,
    string? IconEmoji, string? IconUrl);
public sealed record GroupAccessDto(
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> SystemRoles,
    bool IsOwner);
public sealed record LeaveGroupRequest(Guid? SuccessorOwnerUserId);
public sealed record ModerateMemberRequest([property: MaxLength(300)] string? Reason);
public sealed record GroupBanDto(Guid Id, Guid UserId, string DisplayName, string? Reason, DateTimeOffset CreatedAt);
public sealed record BlockUserRequest(Guid UserId);
public sealed record CreateReportRequest(
    Guid GroupId,
    [property: Required, RegularExpression("^(user|checkin|comment|message)$")] string TargetType,
    Guid? TargetId,
    Guid? ReportedUserId,
    [property: Required, MinLength(3), MaxLength(80)] string Reason,
    [property: MaxLength(1000)] string? Details);
public sealed record ResolveReportRequest(
    [property: Required, RegularExpression("^(resolved|dismissed)$")] string Status,
    [property: MaxLength(1000)] string? Note);
public sealed record ContentReportDto(
    Guid Id, Guid GroupId, Guid ReporterUserId, Guid? ReportedUserId,
    string TargetType, Guid? TargetId, string Reason, string? Details,
    string Status, DateTimeOffset CreatedAt, Guid? ResolvedByUserId,
    DateTimeOffset? ResolvedAt, string? ResolutionNote);
public sealed record AuditLogDto(
    Guid Id, Guid? GroupId, Guid ActorUserId, string Action, string TargetType,
    Guid? TargetId, string? MetadataJson, DateTimeOffset CreatedAt);
public sealed record MemberStatusDto(Guid Id, Guid GroupId, Guid UserId, string DisplayName, string Nickname, int? Age, string StatusText, MoodType Mood, bool IsCurrentUser, string? AvatarUrl, DateTimeOffset? LastCheckInAt, bool HasCheckedInToday, Guid? RoleId = null, string? RoleName = null, string? RoleColor = null, string? Username = null, IReadOnlyList<MemberRoleDto>? Roles = null, string? StatusNote = null, string ActivityStatus = "online", DateTimeOffset? ActivityStatusExpiresAt = null, bool IsOnline = false, DateTimeOffset? LastActiveAt = null, string? AvatarPreset = null, bool IsActiveStatusVisible = true);
public sealed record UpdateStatusRequest([property: MaxLength(100)] string? Note, [property: Required] string ActivityStatus, DateTimeOffset? ExpiresAt);
public sealed record HeartbeatDto(DateTimeOffset LastActiveAt, string ActivityStatus);
public sealed record MemberPresenceDto(Guid UserId, bool IsOnline, DateTimeOffset? LastActiveAt, string ActivityStatus, bool IsVisible = true);
public sealed record CheckInStatusDto(Guid GroupId, DateTimeOffset NextCheckInAt, int MinutesRemaining, int IntervalMinutes, string Prompt);
public sealed record CheckInDto(Guid Id, Guid GroupId, Guid UserId, string MemberName, MoodType Mood, string? PlaceName, double? Latitude, double? Longitude, string VideoUrl, DateTimeOffset CreatedAt, string Note);
public sealed record CheckInVideoUploadDto(
    string ObjectKey,
    string Url,
    long SizeBytes,
    int? Width,
    int? Height,
    long? DurationMs);
public sealed record VlogMapStopDto(Guid CheckInId, Guid UserId, string MemberName, string Nickname, string? AvatarUrl, string? PlaceName, string Note, MoodType Mood, string VideoUrl, double? Latitude, double? Longitude, DateTimeOffset CheckedInAt, bool IsLocationShared, string SlotTime = "12:00");
public sealed record VlogMapDto(Guid GroupId, DateTimeOffset Date, int StopCount, double DistanceKm, List<VlogMapStopDto> Stops, List<string>? SlotTimes = null);
public sealed record MoodSyncDto(Guid GroupId, DateTimeOffset Date, string Title, string Summary, MoodType[] DominantMoods, string NextGenerateTime, DateTimeOffset UpdatedAt);
public sealed record MoodSyncAskResponse(string Answer);
public sealed record MoodSyncMessageDto(Guid Id, string Content, bool IsUser, DateTimeOffset CreatedAt);
public sealed record DailyLogItemDto(Guid Id, DateTimeOffset Time, string Title, string Subtitle, DailyLogType Type, MoodType Mood);
public sealed record DailyLogDto(Guid GroupId, DateTimeOffset Date, string DailyVlogMergeTime, List<DailyLogItemDto> Items);
public sealed record InviteDto(Guid Id, Guid GroupId, string EmailOrPhone, string InviteUrl, string Token, DateTimeOffset ExpiresAt);
public sealed record InvitePreviewDto(Guid Id, Guid GroupId, string GroupName, string? GroupDescription, string EmailOrPhone, DateTimeOffset ExpiresAt, bool IsExpired, bool IsAccepted);
public sealed record AcceptInviteDto(GroupDto Group, bool AlreadyMember);
public sealed record NotificationDto(Guid Id, string Title, string Body, bool IsRead, DateTimeOffset CreatedAt, string Type, string? DataJson);
public sealed record RegisterPushTokenRequest(
    [property: Required, MaxLength(500)] string Token,
    [property: Required, MaxLength(20)] string Platform);
public sealed record NotificationPreferenceDto(bool CheckInReminder, bool MemberCheckIn, bool NewMessage,
    bool MentionReply, bool Invite, bool MoodSyncComplete, TimeOnly? QuietHoursStart, TimeOnly? QuietHoursEnd);
public sealed record ChatMediaDto(
    Guid Id,
    string Url,
    string MediaType,
    string FileName,
    long SizeBytes,
    string Status = "ready",
    int? Width = null,
    int? Height = null,
    long? DurationMs = null,
    string? PreviewUrl = null,
    string? Provider = null,
    string? ProviderMediaId = null);
public sealed record ChatReactionDto(string Emoji, int Count, bool ReactedByMe);
public sealed record ChatReadByDto(Guid UserId, string DisplayName, string? AvatarUrl, DateTimeOffset ReadAt);
public sealed record ChatReadReceiptDto(Guid GroupId, Guid ReaderUserId, string ReaderName, string? AvatarUrl, List<Guid> MessageIds, DateTimeOffset ReadAt);
public sealed record ChatMentionDto(Guid Id, string TargetType, Guid? TargetUserId, string Label, int Start, int Length);
public sealed record ChatMentionInputDto(
    [property: Required, RegularExpression("^(user|system|everyone)$")] string TargetType,
    Guid? TargetUserId,
    [property: Required, MinLength(2), MaxLength(80)] string Label,
    [property: Range(0, 999)] int Start,
    [property: Range(2, 80)] int Length);
public sealed record CheckInReferenceDto(Guid Id, Guid UserId, string AuthorName, string? AvatarUrl, MoodType Mood, string Note, string VideoUrl, DateTimeOffset CreatedAt, bool IsAvailable);
public sealed record ChatMessageDto(Guid Id, Guid GroupId, Guid UserId, Guid? RecipientUserId, string SenderName, string Message, string Status, DateTimeOffset CreatedAt, Guid? ReplyToMessageId, bool IsRecalled, List<ChatMediaDto>? Media = null, List<ChatReactionDto>? Reactions = null, bool IsPinned = false, bool PinnedByMe = false, List<ChatReadByDto>? ReadBy = null, string? SenderAvatarUrl = null, bool IsAiGenerated = false, string? AiModel = null, List<ChatMentionDto>? Mentions = null, CheckInReferenceDto? ReferencedCheckIn = null, string? SystemKey = null, string? SystemDataJson = null);
public sealed record UnreadCountDto(int Count);
public sealed record ConversationSummaryDto(Guid GroupId, Guid? PeerUserId, string Title, string? AvatarUrl, string Preview, DateTimeOffset UpdatedAt, int UnreadCount, bool LastMessageMine, bool LastMessageHasMedia, bool LastMessageRead, string? ReadByAvatarUrl, string? LastMessageMediaType = null, bool LastMessageHasText = false);
public sealed record ChatMessageMutationDto(Guid MessageId, string Kind, Guid ActorUserId, string? Emoji, bool Active);
public sealed record UpdateDarkModeRequest(bool DarkMode);
public sealed record MarkChatReadRequest([property: Required] List<Guid> MessageIds);
public sealed record SettingsDto(int CheckInIntervalMinutes, bool SharePreciseLocation, bool EnableNotifications, bool AutoGenerateMoodSync, string DailyVlogMergeTime, List<string>? CheckInSlotTimes = null);
public sealed record HomeFeedDto(UserDto CurrentUser, GroupDto ActiveGroup, CheckInStatusDto CheckInStatus, List<MemberStatusDto> Members, VlogMapDto VlogMap, MoodSyncDto MoodSync, DailyLogDto DailyLog, int UnreadNotificationCount);
public sealed record CheckInReactionDto(string Emoji, int Count, bool ReactedByMe);
public sealed record CheckInCommentDto(Guid Id, Guid UserId, string AuthorName, string? AvatarUrl, string Content, DateTimeOffset CreatedAt, bool IsMine);
public sealed record CheckInPostDto(Guid Id, Guid GroupId, Guid UserId, string DisplayName, string Nickname, string? AvatarUrl, MoodType Mood, string Note, string? PlaceName, string VideoUrl, DateTimeOffset CreatedAt, bool IsLocationShared, double? Latitude, double? Longitude, bool IsMine, List<CheckInReactionDto> Reactions, int CommentCount, List<CheckInCommentDto> LatestComments, string SlotTime = "12:00", Guid? ShareId = null, Guid? SharedByUserId = null, string? SharedByName = null, string? SharedByAvatarUrl = null, DateTimeOffset? SharedAt = null, bool SharedByMe = false);
public sealed record MemberProfileDto(Guid UserId, Guid GroupId, string DisplayName, string Nickname, string? AvatarUrl, int? Age, string? Pronouns, string? City, string? CountryCode, string? Bio, MoodType Mood, string StatusText, string? AvatarPreset = null);
public sealed record CheckInPageDto(List<CheckInPostDto> Items, int NextOffset, bool HasMore);

public sealed record RegisterRequest(
    [property: Required, MinLength(5), MaxLength(20)] string DisplayName,
    [property: Required, MinLength(5), MaxLength(20), RegularExpression("^[a-zA-Z0-9_]+$")] string Username,
    [property: Required, EmailAddress, MaxLength(120)] string Email,
    [property: Required, MinLength(6), MaxLength(120)] string Password);

public sealed record LoginRequest(
    [property: Required, MinLength(3), MaxLength(120)] string Email,
    [property: Required, MinLength(6), MaxLength(120)] string Password);

public sealed record GoogleLoginRequest(
    [property: Required, MinLength(20)] string IdToken);
public sealed record RefreshTokenRequest(string? RefreshToken);
public sealed record LogoutRequest(string? RefreshToken, bool AllSessions = false);
public sealed record RequestPhoneOtpRequest(
    [property: Required, RegularExpression("^\\+[1-9][0-9]{7,14}$")] string PhoneNumber);
public sealed record VerifyPhoneOtpRequest(
    [property: Required, RegularExpression("^\\+[1-9][0-9]{7,14}$")] string PhoneNumber,
    [property: Required, RegularExpression("^[0-9]{6}$")] string Code);
public sealed record PhoneOtpRequestedDto(DateTimeOffset ExpiresAt, string? DevelopmentCode = null);
public sealed record DeleteAccountRequest(
    [property: Required, RegularExpression("^DELETE$")] string Confirmation);
public sealed record RestoreAccountRequest(
    [property: Required, MinLength(3), MaxLength(120)] string Identifier,
    [property: Required, MinLength(6), MaxLength(120)] string Password);
public sealed record AccountDeletionDto(DateTimeOffset DeletedAt, DateTimeOffset PurgeScheduledFor);
public sealed record RetentionPolicyDto(
    int AccountDeletionGraceDays, int AuditLogDays, int ResolvedReportDays,
    int RevokedSessionDays, int ConsumedOtpHours);

public sealed record UpdateLocationSharingRequest(bool ShareLocationOnVlogMap);
public sealed record UpdateActiveStatusPrivacyRequest(bool HideActiveStatus);
public sealed record PresenceDto(Guid UserId, bool IsOnline, DateTimeOffset? LastActiveAt, bool IsVisible = true);
public sealed record TypingDto(Guid GroupId, Guid UserId, string DisplayName, string? AvatarUrl, Guid? RecipientUserId, bool IsTyping);
public sealed record ChatThemeDto(Guid GroupId, Guid? UserAId, Guid? UserBId, string ThemeKey, string QuickEmoji, Guid UpdatedByUserId, string UpdatedByName, DateTimeOffset UpdatedAt);
public sealed record UpdateChatThemeRequest(
    [property: Required, RegularExpression(
        "^(tapmood|messenger|lavender|sage|starry|ocean|sakura|forest|sunset|neon|clouds|mono)$"
    )]
    string ThemeKey,
    [property: MinLength(1), MaxLength(16)] string? QuickEmoji = null,
    Guid? PeerUserId = null
);

public sealed record UpdateProfileRequest(
    [property: Required, MinLength(5), MaxLength(20), RegularExpression("^[a-zA-Z0-9_]+$")] string Username,
    [property: Required, MinLength(5), MaxLength(20)] string DisplayName,
    DateOnly DateOfBirth,
    [property: Required, RegularExpression("^(he|she|other|private)$")] string Pronouns,
    [property: Required, RegularExpression("^\\+[1-9][0-9]{7,14}$")] string PhoneNumber,
    [property: Required, MinLength(5), MaxLength(100)] string Bio,
    [property: Required, MaxLength(80)] string TimeZone,
    [property: Required, MaxLength(12)] string Language,
    [property: Required, MaxLength(100)] string City,
    [property: Required, RegularExpression("^[A-Z]{2}$")] string CountryCode,
    [property: MaxLength(400)] string? AvatarUrl,
    [property: MaxLength(80)] string? AvatarPreset);

public sealed record UpdateNicknameRequest(
    [property: Required, MinLength(5), MaxLength(30)] string Nickname);

public sealed record GroupMemberPreferencesDto(
    string Nickname,
    bool EnableNotifications,
    bool SharePreciseLocation);

public sealed record UpdateGroupMemberPreferencesRequest(
    [property: MaxLength(30)] string? Nickname,
    bool EnableNotifications,
    bool SharePreciseLocation);

public sealed record CreateGroupRequest(
    [property: Required, MinLength(2), MaxLength(80)] string Name,
    [property: MaxLength(240)] string? Description,
    [property: Range(1, 20)] int ExpectedMemberCount = 20,
    [property: Required, MaxLength(40)] string AvatarPreset = "violet");

public sealed record UpdateGroupRequest(
    [property: Required, MinLength(2), MaxLength(80)] string Name,
    [property: MaxLength(240)] string? Description,
    [property: Range(1, 20)] int ExpectedMemberCount,
    [property: Required, MaxLength(40)] string AvatarPreset = "violet");

public sealed record CreateInviteRequest(
    [property: Required, MinLength(3), MaxLength(120)] string EmailOrPhone);

public sealed record CreateCheckInRequest(
    [property: Required] MoodType Mood,
    [property: MaxLength(120)] string? PlaceName,
    [property: Range(-90, 90)] double? Latitude,
    [property: Range(-180, 180)] double? Longitude,
    [property: Required, MaxLength(400)] string VideoUrl,
    [property: Required, MinLength(1), MaxLength(20)] string Note);

public sealed record SendChatMessageRequest(
    [property: Required, MinLength(1), MaxLength(1000)] string Message,
    Guid? ReplyToMessageId = null,
    List<ChatMentionInputDto>? Mentions = null,
    Guid? ReferencedCheckInId = null);
public sealed record SendChatGifRequest(
    [property: Required, MaxLength(80)] string ProviderMediaId,
    [property: Required, Url, MaxLength(500)] string Url,
    [property: Required, Url, MaxLength(1000)] string PreviewUrl,
    [property: Range(1, 4096)] int Width,
    [property: Range(1, 4096)] int Height,
    [property: MaxLength(50)] string? SearchQuery = null,
    Guid? RecipientUserId = null,
    Guid? ReplyToMessageId = null);
public sealed record MoodSyncAskRequest(
    [property: Required, MinLength(1), MaxLength(500)] string Message);
public sealed record ReactToMessageRequest(
    [property: Required, RegularExpression("^(👍|❤️|😂|😮|😢|😡)$")] string Emoji);
public sealed record ReactToCheckInRequest(
    [property: Required, RegularExpression("^(👍|❤️|😂|😮|😢|😡)$")] string Emoji);
public sealed record CreateCheckInCommentRequest(
    [property: Required, MinLength(1), MaxLength(500)] string Content);

public sealed record UpdateSettingsRequest(
    [property: Range(15, 480)] int CheckInIntervalMinutes,
    bool SharePreciseLocation,
    bool EnableNotifications,
    bool AutoGenerateMoodSync,
    [property: Required, RegularExpression("^([01][0-9]|2[0-3]):[0-5][0-9]$")] string DailyVlogMergeTime,
    List<string>? CheckInSlotTimes = null);
