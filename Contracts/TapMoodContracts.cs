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
    string? TimeZone, string? Language, string? City, string? CountryCode, string? AvatarPreset, bool IsProfileComplete, bool HideActiveStatus, DateTimeOffset? LastActiveAt, bool DarkMode);
public sealed record AuthResultDto(string Token, UserDto User);
public sealed record AvatarUploadDto(string Url);
public sealed record GroupDto(Guid Id, string Name, string? Description, int ExpectedMemberCount, int CheckedInTodayCount, DateTimeOffset CreatedAt);
public sealed record MemberStatusDto(Guid Id, Guid GroupId, Guid UserId, string DisplayName, string Nickname, int? Age, string StatusText, MoodType Mood, bool IsCurrentUser, string? AvatarUrl, DateTimeOffset? LastCheckInAt, bool HasCheckedInToday);
public sealed record CheckInStatusDto(Guid GroupId, DateTimeOffset NextCheckInAt, int MinutesRemaining, int IntervalMinutes, string Prompt);
public sealed record CheckInDto(Guid Id, Guid GroupId, Guid UserId, string MemberName, MoodType Mood, string? PlaceName, double? Latitude, double? Longitude, string VideoUrl, DateTimeOffset CreatedAt, string Note);
public sealed record VlogMapStopDto(Guid CheckInId, Guid UserId, string MemberName, string Nickname, string? AvatarUrl, string? PlaceName, string Note, MoodType Mood, string VideoUrl, double? Latitude, double? Longitude, DateTimeOffset CheckedInAt, bool IsLocationShared);
public sealed record VlogMapDto(Guid GroupId, DateTimeOffset Date, int StopCount, double DistanceKm, List<VlogMapStopDto> Stops);
public sealed record MoodSyncDto(Guid GroupId, DateTimeOffset Date, string Title, string Summary, MoodType[] DominantMoods, string NextGenerateTime, DateTimeOffset UpdatedAt);
public sealed record MoodSyncAskResponse(string Answer);
public sealed record MoodSyncMessageDto(Guid Id, string Content, bool IsUser, DateTimeOffset CreatedAt);
public sealed record DailyLogItemDto(Guid Id, DateTimeOffset Time, string Title, string Subtitle, DailyLogType Type, MoodType Mood);
public sealed record DailyLogDto(Guid GroupId, DateTimeOffset Date, string DailyVlogMergeTime, List<DailyLogItemDto> Items);
public sealed record InviteDto(Guid Id, Guid GroupId, string EmailOrPhone, string InviteUrl, string Token, DateTimeOffset ExpiresAt);
public sealed record InvitePreviewDto(Guid Id, Guid GroupId, string GroupName, string? GroupDescription, string EmailOrPhone, DateTimeOffset ExpiresAt, bool IsExpired, bool IsAccepted);
public sealed record AcceptInviteDto(GroupDto Group, bool AlreadyMember);
public sealed record NotificationDto(Guid Id, string Title, string Body, bool IsRead, DateTimeOffset CreatedAt);
public sealed record ChatMediaDto(Guid Id, string Url, string MediaType, string FileName, long SizeBytes);
public sealed record ChatReactionDto(string Emoji, int Count, bool ReactedByMe);
public sealed record ChatReadByDto(Guid UserId, string DisplayName, string? AvatarUrl, DateTimeOffset ReadAt);
public sealed record ChatReadReceiptDto(Guid GroupId, Guid ReaderUserId, string ReaderName, string? AvatarUrl, List<Guid> MessageIds, DateTimeOffset ReadAt);
public sealed record ChatMessageDto(Guid Id, Guid GroupId, Guid UserId, Guid? RecipientUserId, string SenderName, string Message, string Status, DateTimeOffset CreatedAt, Guid? ReplyToMessageId, bool IsRecalled, List<ChatMediaDto>? Media = null, List<ChatReactionDto>? Reactions = null, bool IsPinned = false, bool PinnedByMe = false, List<ChatReadByDto>? ReadBy = null, string? SenderAvatarUrl = null);
public sealed record UnreadCountDto(int Count);
public sealed record ConversationSummaryDto(Guid GroupId, Guid? PeerUserId, string Title, string? AvatarUrl, string Preview, DateTimeOffset UpdatedAt, int UnreadCount, bool LastMessageMine, bool LastMessageHasMedia, bool LastMessageRead, string? ReadByAvatarUrl);
public sealed record ChatMessageMutationDto(Guid MessageId, string Kind, Guid ActorUserId, string? Emoji, bool Active);
public sealed record UpdateDarkModeRequest(bool DarkMode);
public sealed record MarkChatReadRequest([property: Required] List<Guid> MessageIds);
public sealed record SettingsDto(int CheckInIntervalMinutes, bool SharePreciseLocation, bool EnableNotifications, bool AutoGenerateMoodSync, string DailyVlogMergeTime);
public sealed record HomeFeedDto(UserDto CurrentUser, GroupDto ActiveGroup, CheckInStatusDto CheckInStatus, List<MemberStatusDto> Members, VlogMapDto VlogMap, MoodSyncDto MoodSync, DailyLogDto DailyLog, int UnreadNotificationCount);
public sealed record CheckInReactionDto(string Emoji, int Count, bool ReactedByMe);
public sealed record CheckInCommentDto(Guid Id, Guid UserId, string AuthorName, string? AvatarUrl, string Content, DateTimeOffset CreatedAt, bool IsMine);
public sealed record CheckInPostDto(Guid Id, Guid GroupId, Guid UserId, string DisplayName, string Nickname, string? AvatarUrl, MoodType Mood, string Note, string? PlaceName, string VideoUrl, DateTimeOffset CreatedAt, bool IsLocationShared, double? Latitude, double? Longitude, bool IsMine, List<CheckInReactionDto> Reactions, int CommentCount, List<CheckInCommentDto> LatestComments);
public sealed record MemberProfileDto(Guid UserId, Guid GroupId, string DisplayName, string Nickname, string? AvatarUrl, int? Age, string? Pronouns, string? City, string? CountryCode, string? Bio, MoodType Mood, string StatusText);
public sealed record CheckInPageDto(List<CheckInPostDto> Items, int NextOffset, bool HasMore);

public sealed record RegisterRequest(
    [property: Required, MinLength(5), MaxLength(20)] string DisplayName,
    [property: Required, MinLength(5), MaxLength(20), RegularExpression("^[a-zA-Z0-9_]+$")] string Username,
    [property: Required, EmailAddress, MaxLength(120)] string Email,
    [property: Required, MinLength(6), MaxLength(120)] string Password);

public sealed record LoginRequest(
    [property: Required, EmailAddress, MaxLength(120)] string Email,
    [property: Required, MinLength(6), MaxLength(120)] string Password);

public sealed record GoogleLoginRequest(
    [property: Required, MinLength(20)] string IdToken);

public sealed record UpdateLocationSharingRequest(bool ShareLocationOnVlogMap);
public sealed record UpdateActiveStatusPrivacyRequest(bool HideActiveStatus);
public sealed record PresenceDto(Guid UserId, bool IsOnline, DateTimeOffset? LastActiveAt);
public sealed record TypingDto(Guid GroupId, Guid UserId, string DisplayName, string? AvatarUrl, Guid? RecipientUserId, bool IsTyping);
public sealed record ChatThemeDto(Guid GroupId, Guid? UserAId, Guid? UserBId, string ThemeKey, Guid UpdatedByUserId, string UpdatedByName, DateTimeOffset UpdatedAt);
public sealed record UpdateChatThemeRequest([property: Required, RegularExpression("^(tapmood|messenger|lavender|sage|starry)$")] string ThemeKey, Guid? PeerUserId);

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

public sealed record CreateGroupRequest(
    [property: Required, MinLength(2), MaxLength(80)] string Name,
    [property: MaxLength(240)] string? Description,
    [property: Range(1, 30)] int ExpectedMemberCount = 5);

public sealed record UpdateGroupRequest(
    [property: Required, MinLength(2), MaxLength(80)] string Name,
    [property: MaxLength(240)] string? Description,
    [property: Range(1, 30)] int ExpectedMemberCount);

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
    [property: Required, RegularExpression("^([01][0-9]|2[0-3]):[0-5][0-9]$")] string DailyVlogMergeTime);
