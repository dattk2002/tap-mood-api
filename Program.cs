using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("TapMoodUi", policy =>
        policy
            .WithOrigins(
                "http://localhost:3000",
                "http://localhost:5198",
                "http://localhost:8080",
                "http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "TapMood API",
        Version = "v1",
        Description = "API for TapMood group mood check-ins, VlogMap, MoodSync and daily activity."
    });
});
builder.Services.AddSingleton<TapMoodStore>();

var app = builder.Build();

app.UseCors("TapMoodUi");
app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => Results.Redirect("/swagger"))
    .ExcludeFromDescription();

app.MapGet("/api/health", () => new HealthResponse("ok", DateTimeOffset.UtcNow))
    .WithTags("System")
    .WithName("GetHealth");

app.MapGet("/api/me", (TapMoodStore store) => Results.Ok(store.CurrentUser))
    .WithTags("Users")
    .WithName("GetCurrentUser");

app.MapGet("/api/groups", (TapMoodStore store) => Results.Ok(store.Groups))
    .WithTags("Groups")
    .WithName("GetGroups");

app.MapGet("/api/groups/{groupId:guid}", (Guid groupId, TapMoodStore store) =>
{
    var group = store.FindGroup(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));

    return Results.Ok(group);
})
    .WithTags("Groups")
    .WithName("GetGroupById");

app.MapPost("/api/groups", (CreateGroupRequest request, TapMoodStore store) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    var group = store.CreateGroup(request);
    return Results.Created($"/api/groups/{group.Id}", group);
})
    .WithTags("Groups")
    .WithName("CreateGroup");

app.MapGet("/api/groups/{groupId:guid}/home", (Guid groupId, TapMoodStore store) =>
{
    var group = store.FindGroup(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));

    return Results.Ok(store.BuildHome(groupId));
})
    .WithTags("Home")
    .WithName("GetGroupHome");

app.MapGet("/api/groups/{groupId:guid}/members", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.Members.Where(member => member.GroupId == groupId).ToList());
})
    .WithTags("Members")
    .WithName("GetGroupMembers");

app.MapPost("/api/groups/{groupId:guid}/invites", (Guid groupId, CreateInviteRequest request, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));

    var validation = Validate(request);
    if (validation is not null) return validation;

    var invite = store.CreateInvite(groupId, request);
    return Results.Created($"/api/groups/{groupId}/invites/{invite.Id}", invite);
})
    .WithTags("Invites")
    .WithName("CreateInvite");

app.MapGet("/api/groups/{groupId:guid}/checkins/status", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GetCheckInStatus(groupId));
})
    .WithTags("Check-ins")
    .WithName("GetCheckInStatus");

app.MapGet("/api/groups/{groupId:guid}/checkins", (Guid groupId, int? limit, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GetCheckIns(groupId, limit));
})
    .WithTags("Check-ins")
    .WithName("GetCheckIns");

app.MapGet("/api/groups/{groupId:guid}/checkins/today", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GetTodayCheckIns(groupId));
})
    .WithTags("Check-ins")
    .WithName("GetTodayCheckIns");

app.MapPost("/api/groups/{groupId:guid}/checkins", (Guid groupId, CreateCheckInRequest request, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));

    var validation = Validate(request);
    if (validation is not null) return validation;

    var checkIn = store.CreateCheckIn(groupId, request);
    return Results.Created($"/api/groups/{groupId}/checkins/{checkIn.Id}", checkIn);
})
    .WithTags("Check-ins")
    .WithName("CreateCheckIn");

app.MapGet("/api/groups/{groupId:guid}/vlog-map/today", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GetVlogMap(groupId));
})
    .WithTags("VlogMap")
    .WithName("GetTodayVlogMap");

app.MapGet("/api/groups/{groupId:guid}/mood-sync/today", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GetMoodSync(groupId));
})
    .WithTags("MoodSync")
    .WithName("GetTodayMoodSync");

app.MapPost("/api/groups/{groupId:guid}/mood-sync/generate", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GenerateMoodSync(groupId));
})
    .WithTags("MoodSync")
    .WithName("GenerateMoodSync");

app.MapGet("/api/groups/{groupId:guid}/daily-logs/today", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.GetDailyLogs(groupId));
})
    .WithTags("Daily logs")
    .WithName("GetTodayDailyLogs");

app.MapGet("/api/notifications", (TapMoodStore store) => Results.Ok(store.Notifications))
    .WithTags("Notifications")
    .WithName("GetNotifications");

app.MapPut("/api/notifications/{notificationId:guid}/read", (Guid notificationId, TapMoodStore store) =>
{
    var notification = store.MarkNotificationRead(notificationId);
    if (notification is null) return Results.NotFound(ErrorResponse.From("notification_not_found", "Notification was not found."));

    return Results.Ok(notification);
})
    .WithTags("Notifications")
    .WithName("MarkNotificationRead");

app.MapPut("/api/notifications/read-all", (TapMoodStore store) => Results.Ok(store.MarkAllNotificationsRead()))
    .WithTags("Notifications")
    .WithName("MarkAllNotificationsRead");

app.MapGet("/api/groups/{groupId:guid}/chat/messages", (Guid groupId, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    return Results.Ok(store.ChatMessages.Where(message => message.GroupId == groupId).OrderBy(message => message.CreatedAt).ToList());
})
    .WithTags("Chat")
    .WithName("GetChatMessages");

app.MapPost("/api/groups/{groupId:guid}/chat/messages", (Guid groupId, SendChatMessageRequest request, TapMoodStore store) =>
{
    if (store.FindGroup(groupId) is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));

    var validation = Validate(request);
    if (validation is not null) return validation;

    var message = store.SendChatMessage(groupId, request);
    return Results.Created($"/api/groups/{groupId}/chat/messages/{message.Id}", message);
})
    .WithTags("Chat")
    .WithName("SendChatMessage");

app.MapGet("/api/settings", (TapMoodStore store) => Results.Ok(store.Settings))
    .WithTags("Settings")
    .WithName("GetSettings");

app.MapPut("/api/settings", (UpdateSettingsRequest request, TapMoodStore store) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    return Results.Ok(store.UpdateSettings(request));
})
    .WithTags("Settings")
    .WithName("UpdateSettings");

app.Run();

static IResult? Validate<T>(T request)
{
    var context = new ValidationContext(request!);
    var errors = new List<ValidationResult>();
    if (Validator.TryValidateObject(request!, context, errors, true)) return null;

    var details = errors
        .Select(error => new ValidationError(error.MemberNames.ToArray(), error.ErrorMessage ?? "Invalid value."))
        .ToArray();

    return Results.BadRequest(new ValidationErrorResponse("validation_failed", "Request validation failed.", details));
}

public sealed class TapMoodStore
{
    private readonly Guid _currentUserId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private readonly Guid _defaultGroupId = Guid.Parse("20000000-0000-0000-0000-000000000001");

    public TapMoodStore()
    {
        CurrentUser = new UserDto(_currentUserId, "Bạn", "ban@tapmood.local", "B", null);
        Groups = new List<GroupDto>
        {
            new(_defaultGroupId, "Hội Cạ Cứng", "Nhóm đang theo dõi", 5, 4, DateTimeOffset.UtcNow.AddHours(-2))
        };
        Members = new List<MemberStatusDto>
        {
            new(Guid.Parse("30000000-0000-0000-0000-000000000001"), _defaultGroupId, _currentUserId, "Bạn", "Cần check-in", MoodType.Excited, true, null, DateTimeOffset.UtcNow.AddHours(-2), false),
            new(Guid.Parse("30000000-0000-0000-0000-000000000002"), _defaultGroupId, Guid.Parse("10000000-0000-0000-0000-000000000002"), "Linh", "2 phút trước", MoodType.Happy, false, "https://example.com/avatars/linh.jpg", DateTimeOffset.UtcNow.AddMinutes(-2), true),
            new(Guid.Parse("30000000-0000-0000-0000-000000000003"), _defaultGroupId, Guid.Parse("10000000-0000-0000-0000-000000000003"), "An", "18 phút trước", MoodType.Calm, false, "https://example.com/avatars/an.jpg", DateTimeOffset.UtcNow.AddMinutes(-18), true),
            new(Guid.Parse("30000000-0000-0000-0000-000000000004"), _defaultGroupId, Guid.Parse("10000000-0000-0000-0000-000000000004"), "Mai", "Đang di chuyển", MoodType.Sad, false, "https://example.com/avatars/mai.jpg", DateTimeOffset.UtcNow.AddMinutes(-34), true)
        };
        CheckIns = new List<CheckInDto>
        {
            new(Guid.Parse("40000000-0000-0000-0000-000000000001"), _defaultGroupId, Guid.Parse("10000000-0000-0000-0000-000000000002"), "Linh", MoodType.Happy, "Quán cà phê", 10.776889, 106.700806, "https://example.com/videos/linh-0900.mp4", DateTimeOffset.UtcNow.Date.AddHours(9), "Video 3 giây"),
            new(Guid.Parse("40000000-0000-0000-0000-000000000002"), _defaultGroupId, Guid.Parse("10000000-0000-0000-0000-000000000003"), "An", MoodType.Calm, "Công viên", 10.781101, 106.693220, "https://example.com/videos/an-1000.mp4", DateTimeOffset.UtcNow.Date.AddHours(10), "Ẩn vị trí chính xác")
        };
        Notifications = new List<NotificationDto>
        {
            new(Guid.NewGuid(), "Đến giờ check-in", "Quay video 3 giây để cập nhật mood cho nhóm.", false, DateTimeOffset.UtcNow.AddMinutes(-5)),
            new(Guid.NewGuid(), "MoodSync sắp tổng hợp", "AI sẽ tổng hợp mood nhóm lúc 22:00.", false, DateTimeOffset.UtcNow.AddHours(-1))
        };
        ChatMessages = new List<ChatMessageDto>
        {
            new(Guid.NewGuid(), _defaultGroupId, Guid.Parse("10000000-0000-0000-0000-000000000002"), "Linh", "Tối nay ghép vlog nhớ tag mình nha.", DateTimeOffset.UtcNow.AddMinutes(-26)),
            new(Guid.NewGuid(), _defaultGroupId, _currentUserId, "Bạn", "Ok, mình check-in sau 24 phút nữa.", DateTimeOffset.UtcNow.AddMinutes(-20))
        };
        Settings = new SettingsDto(120, true, true, true, "22:00");
    }

    public UserDto CurrentUser { get; }
    public List<GroupDto> Groups { get; }
    public List<MemberStatusDto> Members { get; }
    public List<CheckInDto> CheckIns { get; }
    public List<NotificationDto> Notifications { get; }
    public List<ChatMessageDto> ChatMessages { get; }
    public SettingsDto Settings { get; private set; }

    public GroupDto? FindGroup(Guid groupId) => Groups.FirstOrDefault(group => group.Id == groupId);

    public GroupDto CreateGroup(CreateGroupRequest request)
    {
        var group = new GroupDto(Guid.NewGuid(), request.Name.Trim(), request.Description?.Trim(), request.ExpectedMemberCount, 1, DateTimeOffset.UtcNow);
        Groups.Add(group);
        Members.Add(new MemberStatusDto(Guid.NewGuid(), group.Id, _currentUserId, CurrentUser.DisplayName, "Cần check-in", MoodType.Neutral, true, CurrentUser.AvatarUrl, null, false));
        return group;
    }

    public HomeFeedDto BuildHome(Guid groupId)
    {
        return new HomeFeedDto(
            CurrentUser,
            FindGroup(groupId)!,
            GetCheckInStatus(groupId),
            Members.Where(member => member.GroupId == groupId).ToList(),
            GetVlogMap(groupId),
            GetMoodSync(groupId),
            GetDailyLogs(groupId),
            Notifications.Count(notification => !notification.IsRead));
    }

    public InviteDto CreateInvite(Guid groupId, CreateInviteRequest request)
    {
        return new InviteDto(Guid.NewGuid(), groupId, request.EmailOrPhone.Trim(), $"https://tapmood.local/invite/{Guid.NewGuid():N}", DateTimeOffset.UtcNow.AddDays(7));
    }

    public CheckInStatusDto GetCheckInStatus(Guid groupId)
    {
        var nextCheckIn = DateTimeOffset.UtcNow.AddMinutes(24);
        return new CheckInStatusDto(groupId, nextCheckIn, 24, Settings.CheckInIntervalMinutes, "Quay video 3 giây để cập nhật vị trí, mood và thêm một mảnh vào vlog ngày hôm nay.");
    }

    public List<CheckInDto> GetCheckIns(Guid groupId, int? limit)
    {
        IEnumerable<CheckInDto> query = CheckIns
            .Where(checkIn => checkIn.GroupId == groupId)
            .OrderByDescending(checkIn => checkIn.CreatedAt);

        if (limit is > 0)
        {
            query = query.Take(limit.Value);
        }

        return query.ToList();
    }

    public List<CheckInDto> GetTodayCheckIns(Guid groupId)
    {
        var today = DateTimeOffset.UtcNow.Date;
        var tomorrow = today.AddDays(1);

        return CheckIns
            .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
            .OrderByDescending(checkIn => checkIn.CreatedAt)
            .ToList();
    }

    public CheckInDto CreateCheckIn(Guid groupId, CreateCheckInRequest request)
    {
        var checkIn = new CheckInDto(
            Guid.NewGuid(),
            groupId,
            _currentUserId,
            CurrentUser.DisplayName,
            request.Mood,
            request.PlaceName?.Trim(),
            request.Latitude,
            request.Longitude,
            request.VideoUrl.Trim(),
            DateTimeOffset.UtcNow,
            request.Note?.Trim());

        CheckIns.Add(checkIn);

        var memberIndex = Members.FindIndex(member => member.GroupId == groupId && member.UserId == _currentUserId);
        if (memberIndex >= 0)
        {
            Members[memberIndex] = Members[memberIndex] with
            {
                StatusText = "Vừa xong",
                Mood = request.Mood,
                LastCheckInAt = checkIn.CreatedAt,
                HasCheckedInToday = true
            };
        }

        return checkIn;
    }

    public VlogMapDto GetVlogMap(Guid groupId)
    {
        var checkIns = CheckIns.Where(checkIn => checkIn.GroupId == groupId).OrderBy(checkIn => checkIn.CreatedAt).ToList();
        var stops = checkIns.Select(checkIn => new VlogMapStopDto(
            checkIn.Id,
            checkIn.MemberName,
            checkIn.PlaceName ?? "Vị trí chưa đặt tên",
            checkIn.Mood,
            checkIn.Latitude,
            checkIn.Longitude,
            checkIn.CreatedAt)).ToList();

        return new VlogMapDto(groupId, DateTimeOffset.UtcNow.Date, stops.Count, 8.4, stops);
    }

    public MoodSyncDto GetMoodSync(Guid groupId)
    {
        return new MoodSyncDto(
            groupId,
            DateTimeOffset.UtcNow.Date,
            "MoodSync hôm nay",
            "Nhóm đang nghiêng về vui và bình yên. AI sẽ tổng hợp cuối ngày.",
            new[] { MoodType.Happy, MoodType.Calm },
            "22:00",
            DateTimeOffset.UtcNow.AddHours(-1));
    }

    public MoodSyncDto GenerateMoodSync(Guid groupId)
    {
        var checkIns = CheckIns.Where(checkIn => checkIn.GroupId == groupId).ToList();
        var moods = checkIns.Select(checkIn => checkIn.Mood).Distinct().DefaultIfEmpty(MoodType.Neutral).ToArray();
        var summary = checkIns.Count == 0
            ? "Nhóm chưa có check-in mới. AI sẽ cập nhật khi có dữ liệu."
            : $"AI đã tổng hợp {checkIns.Count} check-in hôm nay và nhận thấy nhóm đang có mood nổi bật: {string.Join(", ", moods)}.";

        return new MoodSyncDto(groupId, DateTimeOffset.UtcNow.Date, "MoodSync đã cập nhật", summary, moods, Settings.DailyVlogMergeTime, DateTimeOffset.UtcNow);
    }

    public DailyLogDto GetDailyLogs(Guid groupId)
    {
        var items = CheckIns
            .Where(checkIn => checkIn.GroupId == groupId)
            .OrderBy(checkIn => checkIn.CreatedAt)
            .Select(checkIn => new DailyLogItemDto(
                checkIn.Id,
                checkIn.CreatedAt,
                $"{checkIn.MemberName} đã check-in",
                $"Video 3 giây · {checkIn.Mood} · {checkIn.PlaceName ?? "Không rõ địa điểm"}",
                DailyLogType.CheckIn,
                checkIn.Mood))
            .ToList();

        items.Add(new DailyLogItemDto(Guid.NewGuid(), DateTimeOffset.UtcNow.Date.AddHours(11), "MoodSync đã cập nhật", "AI tổng hợp mood nhóm", DailyLogType.MoodSync, MoodType.Excited));

        return new DailyLogDto(groupId, DateTimeOffset.UtcNow.Date, Settings.DailyVlogMergeTime, items.OrderBy(item => item.Time).ToList());
    }

    public ChatMessageDto SendChatMessage(Guid groupId, SendChatMessageRequest request)
    {
        var message = new ChatMessageDto(Guid.NewGuid(), groupId, _currentUserId, CurrentUser.DisplayName, request.Message.Trim(), DateTimeOffset.UtcNow);
        ChatMessages.Add(message);
        return message;
    }

    public NotificationDto? MarkNotificationRead(Guid notificationId)
    {
        var index = Notifications.FindIndex(notification => notification.Id == notificationId);
        if (index < 0)
        {
            return null;
        }

        Notifications[index] = Notifications[index] with { IsRead = true };
        return Notifications[index];
    }

    public List<NotificationDto> MarkAllNotificationsRead()
    {
        for (var index = 0; index < Notifications.Count; index++)
        {
            Notifications[index] = Notifications[index] with { IsRead = true };
        }

        return Notifications;
    }

    public SettingsDto UpdateSettings(UpdateSettingsRequest request)
    {
        Settings = new SettingsDto(
            request.CheckInIntervalMinutes,
            request.SharePreciseLocation,
            request.EnableNotifications,
            request.AutoGenerateMoodSync,
            request.DailyVlogMergeTime.Trim());

        return Settings;
    }
}

public enum MoodType
{
    Neutral,
    Happy,
    Calm,
    Sad,
    Excited,
    Tired,
    Stressed
}

public enum DailyLogType
{
    CheckIn,
    Location,
    MoodSync,
    Chat,
    Invite
}

public sealed record HealthResponse(string Status, DateTimeOffset CheckedAt);
public sealed record ErrorResponse(string Code, string Message)
{
    public static ErrorResponse From(string code, string message) => new(code, message);
}

public sealed record ValidationError(string[] Fields, string Message);
public sealed record ValidationErrorResponse(string Code, string Message, ValidationError[] Errors);

public sealed record UserDto(Guid Id, string DisplayName, string Email, string Initial, string? AvatarUrl);
public sealed record GroupDto(Guid Id, string Name, string? Description, int ExpectedMemberCount, int CheckedInTodayCount, DateTimeOffset CreatedAt);
public sealed record MemberStatusDto(Guid Id, Guid GroupId, Guid UserId, string DisplayName, string StatusText, MoodType Mood, bool IsCurrentUser, string? AvatarUrl, DateTimeOffset? LastCheckInAt, bool HasCheckedInToday);
public sealed record CheckInStatusDto(Guid GroupId, DateTimeOffset NextCheckInAt, int MinutesRemaining, int IntervalMinutes, string Prompt);
public sealed record CheckInDto(Guid Id, Guid GroupId, Guid UserId, string MemberName, MoodType Mood, string? PlaceName, double Latitude, double Longitude, string VideoUrl, DateTimeOffset CreatedAt, string? Note);
public sealed record VlogMapStopDto(Guid CheckInId, string MemberName, string PlaceName, MoodType Mood, double Latitude, double Longitude, DateTimeOffset CheckedInAt);
public sealed record VlogMapDto(Guid GroupId, DateTimeOffset Date, int StopCount, double DistanceKm, List<VlogMapStopDto> Stops);
public sealed record MoodSyncDto(Guid GroupId, DateTimeOffset Date, string Title, string Summary, MoodType[] DominantMoods, string NextGenerateTime, DateTimeOffset UpdatedAt);
public sealed record DailyLogItemDto(Guid Id, DateTimeOffset Time, string Title, string Subtitle, DailyLogType Type, MoodType Mood);
public sealed record DailyLogDto(Guid GroupId, DateTimeOffset Date, string DailyVlogMergeTime, List<DailyLogItemDto> Items);
public sealed record InviteDto(Guid Id, Guid GroupId, string EmailOrPhone, string InviteUrl, DateTimeOffset ExpiresAt);
public sealed record NotificationDto(Guid Id, string Title, string Body, bool IsRead, DateTimeOffset CreatedAt);
public sealed record ChatMessageDto(Guid Id, Guid GroupId, Guid UserId, string SenderName, string Message, DateTimeOffset CreatedAt);
public sealed record SettingsDto(int CheckInIntervalMinutes, bool SharePreciseLocation, bool EnableNotifications, bool AutoGenerateMoodSync, string DailyVlogMergeTime);
public sealed record HomeFeedDto(UserDto CurrentUser, GroupDto ActiveGroup, CheckInStatusDto CheckInStatus, List<MemberStatusDto> Members, VlogMapDto VlogMap, MoodSyncDto MoodSync, DailyLogDto DailyLog, int UnreadNotificationCount);

public sealed record CreateGroupRequest(
    [property: Required, MinLength(2), MaxLength(80)] string Name,
    [property: MaxLength(240)] string? Description,
    [property: Range(1, 30)] int ExpectedMemberCount = 5);

public sealed record CreateInviteRequest(
    [property: Required, MinLength(3), MaxLength(120)] string EmailOrPhone);

public sealed record CreateCheckInRequest(
    [property: Required] MoodType Mood,
    [property: MaxLength(120)] string? PlaceName,
    [property: Range(-90, 90)] double Latitude,
    [property: Range(-180, 180)] double Longitude,
    [property: Required, Url] string VideoUrl,
    [property: MaxLength(280)] string? Note);

public sealed record SendChatMessageRequest(
    [property: Required, MinLength(1), MaxLength(1000)] string Message);

public sealed record UpdateSettingsRequest(
    [property: Range(15, 480)] int CheckInIntervalMinutes,
    bool SharePreciseLocation,
    bool EnableNotifications,
    bool AutoGenerateMoodSync,
    [property: Required, RegularExpression("^([01][0-9]|2[0-3]):[0-5][0-9]$")] string DailyVlogMergeTime);
