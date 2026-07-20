using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PhoneNumbers;
using TapMood.Api.Contracts;
using TapMood.Api.Data;
using TapMood.Api.Hubs;
using TapMood.Api.Models;
using TapMood.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddDbContext<TapMoodDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("TapMoodDb")));
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddHttpClient<CloudinaryAvatarService>();
builder.Services.AddHttpClient<GeminiMoodAssistantService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
});

var jwtService = new JwtTokenService(builder.Configuration);
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtService.GetSecret()));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "TapMood",
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"] ?? "TapMood",
            ValidateLifetime = true
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var cookieName = context.HttpContext.RequestServices
                    .GetRequiredService<IConfiguration>()["Jwt:CookieName"] ?? "tapmood.jwt";
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (string.IsNullOrWhiteSpace(context.Token) &&
                    !string.IsNullOrWhiteSpace(accessToken) &&
                    path.StartsWithSegments("/hubs/realtime"))
                {
                    context.Token = accessToken;
                }
                if (string.IsNullOrWhiteSpace(context.Token) &&
                    context.Request.Cookies.TryGetValue(cookieName, out var token))
                {
                    context.Token = token;
                }
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddSignalR();

builder.Services.AddCors(options =>
{
    var allowedOrigins = (builder.Configuration["Cors:AllowedOrigins"] ??
                          "http://localhost:3000;http://localhost:5198;http://localhost:8080;http://localhost:5173;http://localhost:5000")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    options.AddPolicy("TapMoodUi", policy =>
        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "TapMood API",
        Version = "v1",
        Description = "API for TapMood group mood check-ins, VlogMap, MoodSync, chat and daily activity."
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
    await db.Database.EnsureCreatedAsync();
    await TapMoodSchemaPatch.ApplyAsync(db);
    await BackfillDevPasswords(db);
}

app.UseCors("TapMoodUi");
app.UseAuthentication();
app.UseAuthorization();
app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapGet("/api/health", () => new HealthResponse("ok", DateTimeOffset.UtcNow))
    .WithTags("System")
    .WithName("GetHealth");

app.MapHub<TapMoodRealtimeHub>("/hubs/realtime").RequireAuthorization();

app.MapPost("/api/auth/register", async (RegisterRequest request, HttpContext http, TapMoodDbContext db, JwtTokenService tokens) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    var email = request.Email.Trim().ToLowerInvariant();
    var username = request.Username.Trim().ToLowerInvariant();
    if (await db.Users.AnyAsync(user => user.Email == email))
    {
        return Results.Conflict(ErrorResponse.From("email_exists", "Email is already registered."));
    }
    if (await db.Users.AnyAsync(user => user.Username == username))
    {
        return Results.Conflict(ErrorResponse.From("username_taken", "Username is already registered."));
    }

    var displayName = request.DisplayName.Trim();
    var user = new User
    {
        Id = Guid.NewGuid(),
        DisplayName = displayName,
        Email = email,
        Username = username,
        Initial = displayName[..1].ToUpperInvariant(),
        PasswordHash = PasswordHasher.Hash(request.Password),
        AuthProvider = "password"
    };
    db.Users.Add(user);
    await db.SaveChangesAsync();
    var token = tokens.Create(user);
    SetAuthCookie(http, token);
    return Results.Ok(new AuthResultDto(token, user.ToDto()));
})
    .WithTags("Auth")
    .WithName("Register")
    .AllowAnonymous();

app.MapPost("/api/auth/login", async (LoginRequest request, HttpContext http, TapMoodDbContext db, JwtTokenService tokens) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    var identifier = request.Email.Trim().ToLowerInvariant();
    var user = await db.Users.FirstOrDefaultAsync(user => user.Email == identifier || user.Username == identifier);
    if (user is null || string.IsNullOrWhiteSpace(user.PasswordHash) || !PasswordHasher.Verify(request.Password, user.PasswordHash))
    {
        return Results.Unauthorized();
    }

    var token = tokens.Create(user);
    SetAuthCookie(http, token);
    return Results.Ok(new AuthResultDto(token, user.ToDto()));
})
    .WithTags("Auth")
    .WithName("Login")
    .AllowAnonymous();

app.MapPost("/api/auth/google", async (GoogleLoginRequest request, HttpContext http, TapMoodDbContext db, JwtTokenService tokens) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    // The mobile client obtains the Google id token. Production should validate
    // it against Google's tokeninfo/cert endpoint before trusting the email.
    var email = $"google-{request.IdToken.GetHashCode():x}@tapmood.local";
    var user = await db.Users.FirstOrDefaultAsync(user => user.Email == email);
    if (user is null)
    {
        user = new User
        {
            Id = Guid.NewGuid(),
            DisplayName = "Google user",
            Email = email,
            Initial = "G",
            PasswordHash = "-",
            AuthProvider = "google"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
    }

    var token = tokens.Create(user);
    SetAuthCookie(http, token);
    return Results.Ok(new AuthResultDto(token, user.ToDto()));
})
    .WithTags("Auth")
    .WithName("GoogleLogin")
    .AllowAnonymous();

app.MapPost("/api/auth/logout", (HttpContext http) =>
{
    ClearAuthCookie(http);
    return Results.NoContent();
})
    .WithTags("Auth")
    .WithName("Logout")
    .AllowAnonymous();

app.MapGet("/api/auth/session", async (ClaimsPrincipal principal, HttpContext http, TapMoodDbContext db, JwtTokenService tokens) =>
{
    if (principal.Identity?.IsAuthenticated != true)
    {
        return Results.NoContent();
    }

    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));

    var token = tokens.Create(user);
    SetAuthCookie(http, token);
    return Results.Ok(new AuthResultDto(token, user.ToDto()));
})
    .WithTags("Auth")
    .WithName("GetAuthSession")
    .AllowAnonymous();

app.MapGet("/api/me", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    return user is null
        ? Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."))
        : Results.Ok(user.ToDto());
})
    .WithTags("Users")
    .WithName("GetCurrentUser")
    .RequireAuthorization();

app.MapPut("/api/me/location-sharing", async (UpdateLocationSharingRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    user.ShareLocationOnVlogMap = request.ShareLocationOnVlogMap;
    await db.SaveChangesAsync();
    return Results.Ok(user.ToDto());
})
    .WithTags("Users")
    .WithName("UpdateLocationSharing")
    .RequireAuthorization();

app.MapPut("/api/me/active-status-privacy", async (UpdateActiveStatusPrivacyRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    user.HideActiveStatus = request.HideActiveStatus;
    await db.SaveChangesAsync();
    return Results.Ok(user.ToDto());
})
    .WithTags("Users")
    .WithName("UpdateActiveStatusPrivacy")
    .RequireAuthorization();

app.MapPut("/api/me/dark-mode", async (UpdateDarkModeRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    var userId = GetCurrentUserId(principal);
    var user = await db.Users.FindAsync(userId);
    if (user is null) return Results.NotFound();
    user.DarkMode = request.DarkMode;
    await db.SaveChangesAsync();
    await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(userId)).SendAsync("app.appearance.changed", request);
    return Results.Ok(user.ToDto());
}).WithTags("Users").WithName("UpdateDarkMode").RequireAuthorization();

app.MapPut("/api/me/profile", async (UpdateProfileRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    var username = request.Username.Trim().ToLowerInvariant();
    string phone;
    try
    {
        var phoneUtil = PhoneNumberUtil.GetInstance();
        var parsedPhone = phoneUtil.Parse(request.PhoneNumber.Trim(), null);
        if (!phoneUtil.IsValidNumber(parsedPhone) ||
            phoneUtil.GetNumberType(parsedPhone) != PhoneNumberType.MOBILE)
            return Results.BadRequest(ErrorResponse.From("invalid_mobile_phone", "Enter a valid mobile phone number."));
        phone = phoneUtil.Format(parsedPhone, PhoneNumberFormat.E164);
    }
    catch (NumberParseException)
    {
        return Results.BadRequest(ErrorResponse.From("invalid_mobile_phone", "Enter a valid mobile phone number."));
    }
    if (await db.Users.AnyAsync(item => item.Id != user.Id && item.Username == username))
        return Results.Conflict(ErrorResponse.From("username_taken", "Username is already registered."));
    if (await db.Users.AnyAsync(item => item.Id != user.Id && item.PhoneNumber == phone))
        return Results.Conflict(ErrorResponse.From("phone_taken", "Phone number is already registered."));
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var age = today.Year - request.DateOfBirth.Year;
    if (request.DateOfBirth > today.AddYears(-age)) age--;
    if (age < 12) return Results.BadRequest(ErrorResponse.From("minimum_age", "You must be at least 12 years old."));
    if (string.IsNullOrWhiteSpace(request.AvatarUrl) && string.IsNullOrWhiteSpace(request.AvatarPreset))
        return Results.BadRequest(ErrorResponse.From("avatar_required", "Choose a photo or preset avatar."));

    user.Username = username;
    user.DisplayName = request.DisplayName.Trim();
    user.Initial = user.DisplayName[..1].ToUpperInvariant();
    user.DateOfBirth = request.DateOfBirth;
    user.Pronouns = request.Pronouns;
    user.PhoneNumber = phone;
    user.Bio = request.Bio.Trim();
    user.TimeZone = request.TimeZone.Trim();
    user.Language = request.Language.Trim();
    user.City = request.City.Trim();
    user.CountryCode = request.CountryCode.Trim().ToUpperInvariant();
    user.AvatarUrl = string.IsNullOrWhiteSpace(request.AvatarUrl) ? null : request.AvatarUrl.Trim();
    user.AvatarPreset = string.IsNullOrWhiteSpace(request.AvatarPreset) ? null : request.AvatarPreset.Trim();
    await db.SaveChangesAsync();
    return Results.Ok(user.ToDto());
})
    .WithTags("Users")
    .WithName("UpdateProfile")
    .RequireAuthorization();

app.MapPost("/api/me/avatar", async (IFormFile file, ClaimsPrincipal principal, CloudinaryAvatarService cloudinary, TapMoodDbContext db, CancellationToken cancellationToken) =>
{
    if (file.Length == 0 || file.Length > 5 * 1024 * 1024)
        return Results.BadRequest(ErrorResponse.From("invalid_avatar", "Avatar must be between 1 byte and 5 MB."));
    if (file.ContentType is not ("image/jpeg" or "image/png" or "image/webp"))
        return Results.BadRequest(ErrorResponse.From("invalid_avatar_type", "Use a JPEG, PNG, or WebP image."));
    if (!cloudinary.IsConfigured)
        return Results.Problem(statusCode: 503, title: "Cloudinary is not configured", extensions: new Dictionary<string, object?> { ["code"] = "cloudinary_not_configured" });
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    var url = await cloudinary.UploadAsync(file, user.Id, cancellationToken);
    user.AvatarUrl = url;
    user.AvatarPreset = null;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(new AvatarUploadDto(url));
})
    .DisableAntiforgery()
    .WithTags("Users")
    .WithName("UploadAvatar")
    .RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/me/nickname", async (Guid groupId, UpdateNicknameRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var userId = GetCurrentUserId(principal);
    var member = await db.GroupMembers.Include(item => item.User)
        .FirstOrDefaultAsync(item => item.GroupId == groupId && item.UserId == userId);
    if (member is null) return Results.NotFound(ErrorResponse.From("membership_not_found", "Membership was not found."));
    member.Nickname = request.Nickname.Trim();
    await db.SaveChangesAsync();
    return Results.Ok(member.ToDto(userId));
})
    .WithTags("Groups")
    .WithName("UpdateOwnGroupNickname")
    .RequireAuthorization();

app.MapGet("/api/groups", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    var groups = await db.GroupMembers
        .Where(member => member.UserId == currentUserId)
        .Include(member => member.Group)
        .Select(member => member.Group!)
        .OrderByDescending(group => group.CreatedAt)
        .ToListAsync();
    var todayCounts = await GetTodayCheckInCounts(db);
    return Results.Ok(groups.Select(group => group.ToDto(todayCounts.GetValueOrDefault(group.Id))).ToList());
})
    .WithTags("Groups")
    .WithName("GetGroups")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    var todayCounts = await GetTodayCheckInCounts(db);
    return Results.Ok(group.ToDto(todayCounts.GetValueOrDefault(group.Id)));
})
    .WithTags("Groups")
    .WithName("GetGroupById")
    .RequireAuthorization();

app.MapPost("/api/groups", async (CreateGroupRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var group = new Group
    {
        Id = Guid.NewGuid(),
        Name = request.Name.Trim(),
        Description = request.Description?.Trim(),
        ExpectedMemberCount = request.ExpectedMemberCount,
        CreatedAt = DateTimeOffset.UtcNow
    };

    db.Groups.Add(group);
    db.GroupMembers.Add(new GroupMember
    {
        Id = Guid.NewGuid(),
        GroupId = group.Id,
        UserId = GetCurrentUserId(principal),
        StatusText = "Cần check-in",
        Mood = MoodType.Neutral,
        Tags = "owner"
    });

    await db.SaveChangesAsync();
    return Results.Created($"/api/groups/{group.Id}", group.ToDto(0));
})
    .WithTags("Groups")
    .WithName("CreateGroup")
    .RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}", async (Guid groupId, UpdateGroupRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    group.Name = request.Name.Trim();
    group.Description = request.Description?.Trim();
    group.ExpectedMemberCount = request.ExpectedMemberCount;
    await db.SaveChangesAsync();

    var todayCounts = await GetTodayCheckInCounts(db);
    return Results.Ok(group.ToDto(todayCounts.GetValueOrDefault(group.Id)));
})
    .WithTags("Groups")
    .WithName("UpdateGroup")
    .RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    db.Groups.Remove(group);
    await db.SaveChangesAsync();
    return Results.NoContent();
})
    .WithTags("Groups")
    .WithName("DeleteGroup")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/home", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, GeminiMoodAssistantService moodAssistant) =>
{
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var user = await db.Users.FindAsync(currentUserId);
    var settings = await GetGroupSettingsEntity(db, groupId);
    var todayCounts = await GetTodayCheckInCounts(db);
    var members = await db.GroupMembers.Include(member => member.User)
        .Where(member => member.GroupId == groupId)
        .OrderByDescending(member => member.UserId == currentUserId)
        .ThenBy(member => member.User!.DisplayName)
        .ToListAsync();
    var unread = await db.Notifications.CountAsync(notification => notification.UserId == currentUserId && !notification.IsRead);

    return Results.Ok(new HomeFeedDto(
        user!.ToDto(),
        group.ToDto(todayCounts.GetValueOrDefault(group.Id)),
        BuildCheckInStatus(groupId, settings),
        members.Select(member => member.ToDto(currentUserId)).ToList(),
        await BuildVlogMap(db, groupId),
        await BuildMoodSync(db, groupId, settings, moodAssistant),
        await BuildDailyLog(db, groupId, settings),
        unread));
})
    .WithTags("Home")
    .WithName("GetGroupHome")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/members", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var members = await db.GroupMembers.Include(member => member.User)
        .Where(member => member.GroupId == groupId)
        .OrderByDescending(member => member.UserId == currentUserId)
        .ThenBy(member => member.User!.DisplayName)
        .ToListAsync();

    return Results.Ok(members.Select(member => member.ToDto(currentUserId)).ToList());
})
    .WithTags("Members")
    .WithName("GetGroupMembers")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/invites", async (Guid groupId, CreateInviteRequest request, ClaimsPrincipal principal, HttpContext http, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;

    var invite = new GroupInvite
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        CreatedByUserId = currentUserId,
        Token = Guid.NewGuid().ToString("N"),
        EmailOrPhone = request.EmailOrPhone.Trim(),
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
    };
    db.GroupInvites.Add(invite);
    await db.SaveChangesAsync();

    var dto = new InviteDto(invite.Id, invite.GroupId, invite.EmailOrPhone, BuildInviteUrl(http, invite.Token), invite.Token, invite.ExpiresAt);
    return Results.Created($"/api/invites/{invite.Token}", dto);
})
    .WithTags("Invites")
    .WithName("CreateInvite")
    .RequireAuthorization();

app.MapGet("/api/invites/{token}", async (string token, TapMoodDbContext db) =>
{
    var invite = await db.GroupInvites.Include(item => item.Group)
        .FirstOrDefaultAsync(item => item.Token == token);
    if (invite is null) return Results.NotFound(ErrorResponse.From("invite_not_found", "Invite was not found."));

    return Results.Ok(new InvitePreviewDto(
        invite.Id,
        invite.GroupId,
        invite.Group?.Name ?? "",
        invite.Group?.Description,
        invite.EmailOrPhone,
        invite.ExpiresAt,
        invite.ExpiresAt <= DateTimeOffset.UtcNow,
        false));
})
    .WithTags("Invites")
    .WithName("GetInvite");

app.MapPost("/api/invites/{token}/accept", async (string token, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var invite = await db.GroupInvites.Include(item => item.Group)
        .FirstOrDefaultAsync(item => item.Token == token);
    if (invite is null) return Results.NotFound(ErrorResponse.From("invite_not_found", "Invite was not found."));
    if (invite.ExpiresAt <= DateTimeOffset.UtcNow) return Results.BadRequest(ErrorResponse.From("invite_expired", "Invite has expired."));

    var currentUserId = GetCurrentUserId(principal);
    var alreadyMember = await db.GroupMembers.AnyAsync(member => member.GroupId == invite.GroupId && member.UserId == currentUserId);
    if (!alreadyMember)
    {
        db.GroupMembers.Add(new GroupMember
        {
            Id = Guid.NewGuid(),
            GroupId = invite.GroupId,
            UserId = currentUserId,
            StatusText = "Chưa check-in",
            Mood = MoodType.Neutral,
            Nickname = "",
            Tags = "invited"
        });
    }

    invite.AcceptedAt = DateTimeOffset.UtcNow;
    invite.AcceptedByUserId = currentUserId;
    await db.SaveChangesAsync();

    var todayCounts = await GetTodayCheckInCounts(db);
    return Results.Ok(new AcceptInviteDto(invite.Group!.ToDto(todayCounts.GetValueOrDefault(invite.GroupId)), alreadyMember));
})
    .WithTags("Invites")
    .WithName("AcceptInvite")
    .RequireAuthorization();

app.MapGet("/invite/{token}", (string token, HttpContext http) =>
{
    var uiBaseUrl = http.RequestServices.GetRequiredService<IConfiguration>()["App:UiBaseUrl"] ?? "http://localhost:3000";
    return Results.Redirect($"{uiBaseUrl.TrimEnd('/')}/invite/{token}");
})
    .WithTags("Invites")
    .WithName("RedirectInvite");

app.MapGet("/api/groups/{groupId:guid}/checkins/status", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    return Results.Ok(BuildCheckInStatus(groupId, await GetGroupSettingsEntity(db, groupId)));
})
    .WithTags("Check-ins")
    .WithName("GetCheckInStatus")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/checkins", async (Guid groupId, int? limit, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    var query = db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId)
        .OrderByDescending(checkIn => checkIn.CreatedAt);

    var checkIns = limit is > 0 ? await query.Take(limit.Value).ToListAsync() : await query.ToListAsync();
    return Results.Ok(checkIns.Select(checkIn => checkIn.ToDto()).ToList());
})
    .WithTags("Check-ins")
    .WithName("GetCheckIns")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/checkins/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .OrderByDescending(checkIn => checkIn.CreatedAt)
        .ToListAsync();

    return Results.Ok(checkIns.Select(checkIn => checkIn.ToDto()).ToList());
})
    .WithTags("Check-ins")
    .WithName("GetTodayCheckIns")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/checkins", async (Guid groupId, CreateCheckInRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;
    if (request.Latitude.HasValue != request.Longitude.HasValue)
        return Results.BadRequest(ErrorResponse.From("invalid_location", "Latitude and longitude must both be provided or both omitted."));

    var checkIn = new CheckIn
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        UserId = currentUserId,
        Mood = request.Mood,
        PlaceName = request.PlaceName?.Trim(),
        Latitude = request.Latitude,
        Longitude = request.Longitude,
        VideoUrl = request.VideoUrl.Trim(),
        CreatedAt = DateTimeOffset.UtcNow,
        Note = request.Note.Trim()
    };

    db.CheckIns.Add(checkIn);

    var member = await db.GroupMembers.FirstOrDefaultAsync(member => member.GroupId == groupId && member.UserId == currentUserId);
    if (member is not null)
    {
        member.StatusText = "Vừa xong";
        member.Mood = request.Mood;
        member.LastCheckInAt = checkIn.CreatedAt;
        member.HasCheckedInToday = true;
    }

    await db.SaveChangesAsync();
    await db.Entry(checkIn).Reference(item => item.User).LoadAsync();
    await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("story.changed", checkIn.ToDto());
    return Results.Created($"/api/groups/{groupId}/checkins/{checkIn.Id}", checkIn.ToDto());
})
    .WithTags("Check-ins")
    .WithName("CreateCheckIn")
    .RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/checkins/{checkInId:guid}", async (Guid groupId, Guid checkInId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var checkIn = await db.CheckIns.FirstOrDefaultAsync(item => item.Id == checkInId && item.GroupId == groupId);
    if (checkIn is null) return Results.NotFound(ErrorResponse.From("checkin_not_found", "Check-in was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (checkIn.UserId != currentUserId && !await IsGroupLeader(db, groupId, currentUserId)) return Results.Forbid();

    db.CheckInReactions.RemoveRange(db.CheckInReactions.Where(item => item.CheckInId == checkInId));
    db.CheckInComments.RemoveRange(db.CheckInComments.Where(item => item.CheckInId == checkInId));
    db.CheckIns.Remove(checkIn);
    await db.SaveChangesAsync();
    return Results.NoContent();
})
    .WithTags("Check-ins")
    .WithName("DeleteCheckIn")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/feed/checkins/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();
    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns.Include(item => item.User)
        .Where(item => item.GroupId == groupId && item.CreatedAt >= today && item.CreatedAt < tomorrow)
        .OrderByDescending(item => item.CreatedAt).ToListAsync();
    return Results.Ok(await BuildCheckInPosts(db, groupId, checkIns, currentUserId));
}).WithTags("Feed").WithName("GetTodayCheckInFeed").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/checkins/{checkInId:guid}/reaction", async (Guid groupId, Guid checkInId, ReactToCheckInRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!await db.CheckIns.AnyAsync(item => item.Id == checkInId && item.GroupId == groupId)) return Results.NotFound();
    var reaction = await db.CheckInReactions.FirstOrDefaultAsync(item => item.CheckInId == checkInId && item.UserId == userId);
    if (reaction is null) db.CheckInReactions.Add(new CheckInReaction { Id = Guid.NewGuid(), CheckInId = checkInId, UserId = userId, Emoji = request.Emoji });
    else if (reaction.Emoji == request.Emoji) db.CheckInReactions.Remove(reaction);
    else reaction.Emoji = request.Emoji;
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Feed").WithName("ReactToCheckIn").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/checkins/{checkInId:guid}/comments", async (Guid groupId, Guid checkInId, int? offset, int? limit, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    if (!await db.CheckIns.AnyAsync(item => item.Id == checkInId && item.GroupId == groupId)) return Results.NotFound();
    var take = Math.Clamp(limit ?? 3, 1, 20);
    var skip = Math.Max(0, offset ?? 0);
    var comments = await db.CheckInComments.Include(item => item.User).Where(item => item.CheckInId == checkInId)
        .OrderByDescending(item => item.CreatedAt).Skip(skip).Take(take).ToListAsync();
    var userId = GetCurrentUserId(principal);
    return Results.Ok(comments.Select(item => new CheckInCommentDto(item.Id, item.UserId, item.User?.DisplayName ?? string.Empty, item.User?.AvatarUrl, item.Content, item.CreatedAt, item.UserId == userId)).ToList());
}).WithTags("Feed").WithName("GetCheckInComments").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/checkins/{checkInId:guid}/comments", async (Guid groupId, Guid checkInId, CreateCheckInCommentRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!await db.CheckIns.AnyAsync(item => item.Id == checkInId && item.GroupId == groupId)) return Results.NotFound();
    var validation = Validate(request); if (validation is not null) return validation;
    var comment = new CheckInComment { Id = Guid.NewGuid(), CheckInId = checkInId, UserId = userId, Content = request.Content.Trim(), CreatedAt = DateTimeOffset.UtcNow };
    db.CheckInComments.Add(comment); await db.SaveChangesAsync();
    await db.Entry(comment).Reference(item => item.User).LoadAsync();
    return Results.Created($"/api/groups/{groupId}/checkins/{checkInId}/comments/{comment.Id}", new CheckInCommentDto(comment.Id, userId, comment.User?.DisplayName ?? string.Empty, comment.User?.AvatarUrl, comment.Content, comment.CreatedAt, true));
}).WithTags("Feed").WithName("CreateCheckInComment").RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/checkins/{checkInId:guid}/comments/{commentId:guid}", async (Guid groupId, Guid checkInId, Guid commentId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    if (!await db.CheckIns.AnyAsync(item => item.Id == checkInId && item.GroupId == groupId)) return Results.NotFound();
    var comment = await db.CheckInComments.FirstOrDefaultAsync(item => item.Id == commentId && item.CheckInId == checkInId);
    if (comment is null) return Results.NotFound();
    if (comment.UserId != GetCurrentUserId(principal)) return Results.Forbid();
    db.CheckInComments.Remove(comment); await db.SaveChangesAsync(); return Results.NoContent();
}).WithTags("Feed").WithName("DeleteCheckInComment").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/members/{memberUserId:guid}/profile", async (Guid groupId, Guid memberUserId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    var member = await db.GroupMembers.Include(item => item.User).FirstOrDefaultAsync(item => item.GroupId == groupId && item.UserId == memberUserId);
    if (member?.User is null) return Results.NotFound();
    var today = DateOnly.FromDateTime(DateTime.UtcNow); int? age = null;
    if (member.User.DateOfBirth is { } birth) { age = today.Year - birth.Year; if (birth > today.AddYears(-age.Value)) age--; }
    return Results.Ok(new MemberProfileDto(memberUserId, groupId, member.User.DisplayName, member.Nickname, member.User.AvatarUrl, age, member.User.Pronouns == "private" ? null : member.User.Pronouns, member.User.City, member.User.CountryCode, member.User.Bio, member.Mood, member.StatusText));
}).WithTags("Users").WithName("GetMemberProfile").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/members/{memberUserId:guid}/checkins", async (Guid groupId, Guid memberUserId, int? offset, int? limit, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();
    var skip = Math.Max(0, offset ?? 0); var take = Math.Clamp(limit ?? 5, 1, 20);
    var query = db.CheckIns.Include(item => item.User).Where(item => item.GroupId == groupId && item.UserId == memberUserId).OrderByDescending(item => item.CreatedAt);
    var checkIns = await query.Skip(skip).Take(take + 1).ToListAsync();
    var hasMore = checkIns.Count > take; if (hasMore) checkIns.RemoveAt(checkIns.Count - 1);
    return Results.Ok(new CheckInPageDto(await BuildCheckInPosts(db, groupId, checkIns, currentUserId), skip + checkIns.Count, hasMore));
}).WithTags("Users").WithName("GetMemberCheckIns").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/vlog-map/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    return Results.Ok(await BuildVlogMap(db, groupId));
})
    .WithTags("VlogMap")
    .WithName("GetTodayVlogMap")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/mood-sync/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, GeminiMoodAssistantService moodAssistant) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    return Results.Ok(await BuildMoodSync(db, groupId, await GetGroupSettingsEntity(db, groupId), moodAssistant));
})
    .WithTags("MoodSync")
    .WithName("GetTodayMoodSync")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/mood-sync/generate", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, GeminiMoodAssistantService moodAssistant) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    return Results.Ok(await BuildMoodSync(db, groupId, await GetGroupSettingsEntity(db, groupId), moodAssistant, true));
})
    .WithTags("MoodSync")
    .WithName("GenerateMoodSync")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/mood-sync/ask", async (Guid groupId, MoodSyncAskRequest request, ClaimsPrincipal principal, TapMoodDbContext db, GeminiMoodAssistantService moodAssistant, CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!await db.Groups.AnyAsync(group => group.Id == groupId, cancellationToken)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!moodAssistant.IsConfigured) return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "MoodSync chưa được cấu hình", detail: "Hãy cấu hình Gemini__ApiKey trên máy chủ.");

    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns
        .Where(item => item.GroupId == groupId && item.CreatedAt >= today && item.CreatedAt < tomorrow)
        .ToListAsync(cancellationToken);
    var answer = await moodAssistant.AskAsync(checkIns, request.Message, cancellationToken);
    if (answer is not null)
    {
        var now = DateTimeOffset.UtcNow;
        db.MoodSyncMessages.AddRange(
            new MoodSyncMessage { Id = Guid.NewGuid(), GroupId = groupId, UserId = userId, Content = request.Message, IsUser = true, CreatedAt = now },
            new MoodSyncMessage { Id = Guid.NewGuid(), GroupId = groupId, UserId = userId, Content = answer, IsUser = false, CreatedAt = now.AddTicks(1) });
        await db.SaveChangesAsync(cancellationToken);
    }
    return answer is null
        ? Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "MoodSync tạm thời chưa thể trả lời", detail: "Vui lòng thử lại sau.")
        : Results.Ok(new MoodSyncAskResponse(answer));
})
    .WithTags("MoodSync")
    .WithName("AskMoodSync")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/mood-sync/messages", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, CancellationToken cancellationToken) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    var messages = await db.MoodSyncMessages.AsNoTracking()
        .Where(message => message.GroupId == groupId && message.UserId == userId)
        .OrderBy(message => message.CreatedAt).Take(200)
        .Select(message => new MoodSyncMessageDto(message.Id, message.Content, message.IsUser, message.CreatedAt))
        .ToListAsync(cancellationToken);
    return Results.Ok(messages);
}).WithTags("MoodSync").WithName("GetMoodSyncMessages").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/daily-logs/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    return Results.Ok(await BuildDailyLog(db, groupId, await GetGroupSettingsEntity(db, groupId)));
})
    .WithTags("Daily logs")
    .WithName("GetTodayDailyLogs")
    .RequireAuthorization();

app.MapGet("/api/notifications", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    var notifications = await db.Notifications
        .Where(notification => notification.UserId == currentUserId)
        .OrderByDescending(notification => notification.CreatedAt)
        .ToListAsync();

    return Results.Ok(notifications.Select(notification => notification.ToDto()).ToList());
})
    .WithTags("Notifications")
    .WithName("GetNotifications")
    .RequireAuthorization();

app.MapPut("/api/notifications/{notificationId:guid}/read", async (Guid notificationId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    var notification = await db.Notifications.FirstOrDefaultAsync(item => item.Id == notificationId && item.UserId == currentUserId);
    if (notification is null) return Results.NotFound(ErrorResponse.From("notification_not_found", "Notification was not found."));

    notification.IsRead = true;
    await db.SaveChangesAsync();
    return Results.Ok(notification.ToDto());
})
    .WithTags("Notifications")
    .WithName("MarkNotificationRead")
    .RequireAuthorization();

app.MapPut("/api/notifications/read-all", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    var notifications = await db.Notifications.Where(notification => notification.UserId == currentUserId).ToListAsync();
    foreach (var notification in notifications)
    {
        notification.IsRead = true;
    }

    await db.SaveChangesAsync();
    return Results.Ok(notifications.Select(notification => notification.ToDto()).ToList());
})
    .WithTags("Notifications")
    .WithName("MarkAllNotificationsRead")
    .RequireAuthorization();

app.MapGet("/api/chat/unread-count", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    var count = await db.ChatMessageReads.CountAsync(read => read.UserId == currentUserId && read.ReadAt == null);
    return Results.Ok(new UnreadCountDto(count));
})
    .WithTags("Chat")
    .WithName("GetChatUnreadCount")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/chat/conversations", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound();
    var members = await db.GroupMembers.Include(item => item.User).Where(item => item.GroupId == groupId && item.UserId != userId).ToListAsync();
    var messages = await db.ChatMessages.Include(item => item.User).Where(item => item.GroupId == groupId).OrderBy(item => item.CreatedAt).ToListAsync();
    var messageIds = messages.Select(item => item.Id).ToList();
    var reads = await db.ChatMessageReads.Where(item => messageIds.Contains(item.MessageId)).ToListAsync();
    var mediaIds = await db.ChatMedia.Where(item => messageIds.Contains(item.MessageId)).Select(item => item.MessageId).Distinct().ToListAsync();
    var result = new List<ConversationSummaryDto>();

    ConversationSummaryDto? Build(IEnumerable<ChatMessage> source, Guid? peerId, string title, string? avatar)
    {
        var list = source.Where(item => !item.Message.StartsWith("[theme:")).ToList();
        if (list.Count == 0) return null;
        var last = list[^1];
        var hasMedia = mediaIds.Contains(last.Id);
        var mine = last.UserId == userId;
        var unread = list.Count(item => item.UserId != userId && reads.Any(read => read.MessageId == item.Id && read.UserId == userId && read.ReadAt == null));
        var lastRead = mine && reads.Any(read => read.MessageId == last.Id && read.UserId != userId && read.ReadAt != null);
        var readerId = reads.FirstOrDefault(read => read.MessageId == last.Id && read.UserId != userId && read.ReadAt != null)?.UserId;
        var readerAvatar = readerId.HasValue ? members.FirstOrDefault(member => member.UserId == readerId.Value)?.User?.AvatarUrl : null;
        var preview = last.IsRecalled ? "Tin nhắn đã được thu hồi" : hasMedia ? (mine ? "Bạn đã gửi một ảnh." : $"{last.User?.DisplayName ?? title} đã gửi một ảnh.") : (mine ? $"Bạn: {last.Message}" : last.Message);
        return new ConversationSummaryDto(groupId, peerId, title, avatar, preview, last.CreatedAt, unread, mine, hasMedia, lastRead, readerAvatar);
    }

    var groupSummary = Build(messages.Where(item => item.RecipientUserId == null), null, group.Name, null);
    if (groupSummary is not null) result.Add(groupSummary);
    foreach (var member in members)
    {
        var summary = Build(messages.Where(item => (item.UserId == userId && item.RecipientUserId == member.UserId) || (item.UserId == member.UserId && item.RecipientUserId == userId)), member.UserId, member.User?.DisplayName ?? member.Nickname, member.User?.AvatarUrl);
        if (summary is not null) result.Add(summary);
    }
    return Results.Ok(result.OrderByDescending(item => item.UpdatedAt));
}).WithTags("Chat").WithName("GetChatConversations").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/chat/read", async (Guid groupId, MarkChatReadRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    var ids = await db.ChatMessages.Where(message => message.GroupId == groupId && request.MessageIds.Contains(message.Id) && message.UserId != userId).Select(message => message.Id).ToListAsync();
    await MarkMessagesRead(db, ids, userId, groupId, realtime);
    await SendUnreadCounts(realtime, db, [userId]);
    return Results.NoContent();
}).WithTags("Chat").WithName("MarkChatRead").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/chat/messages", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var messages = await db.ChatMessages.Include(message => message.User)
        .Where(message => message.GroupId == groupId && message.RecipientUserId == null && !db.ChatMessageHidden.Any(hidden => hidden.MessageId == message.Id && hidden.UserId == currentUserId))
        .OrderBy(message => message.CreatedAt)
        .ToListAsync();

    await MarkMessagesRead(db, messages.Select(message => message.Id), currentUserId, groupId, realtime);
    return Results.Ok(await BuildChatDtos(db, messages, currentUserId));
})
    .WithTags("Chat")
    .WithName("GetChatMessages")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/chat/theme", async (Guid groupId, Guid? peerUserId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    Guid? userA = null, userB = null;
    if (peerUserId.HasValue)
    {
        if (!await IsGroupMember(db, groupId, peerUserId.Value)) return Results.NotFound();
        (userA, userB) = userId.CompareTo(peerUserId.Value) < 0 ? (userId, peerUserId.Value) : (peerUserId.Value, userId);
    }
    var theme = await db.ChatThemes.AsNoTracking().FirstOrDefaultAsync(item => item.GroupId == groupId && item.UserAId == userA && item.UserBId == userB);
    if (theme is null) return Results.Ok(new ChatThemeDto(groupId, userA, userB, "tapmood", userId, string.Empty, DateTimeOffset.UtcNow));
    var updater = await db.Users.Where(item => item.Id == theme.UpdatedByUserId).Select(item => item.DisplayName).FirstOrDefaultAsync() ?? string.Empty;
    return Results.Ok(new ChatThemeDto(groupId, userA, userB, theme.ThemeKey, theme.UpdatedByUserId, updater, theme.UpdatedAt));
}).WithTags("Chat").WithName("GetChatTheme").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/chat/theme", async (Guid groupId, UpdateChatThemeRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    Guid? userA = null, userB = null;
    if (request.PeerUserId.HasValue)
    {
        if (!await IsGroupMember(db, groupId, request.PeerUserId.Value)) return Results.NotFound();
        (userA, userB) = userId.CompareTo(request.PeerUserId.Value) < 0 ? (userId, request.PeerUserId.Value) : (request.PeerUserId.Value, userId);
    }
    var now = DateTimeOffset.UtcNow;
    var theme = await db.ChatThemes.FirstOrDefaultAsync(item => item.GroupId == groupId && item.UserAId == userA && item.UserBId == userB);
    if (theme is null)
    {
        theme = new ChatTheme { Id = Guid.NewGuid(), GroupId = groupId, UserAId = userA, UserBId = userB };
        db.ChatThemes.Add(theme);
    }
    theme.ThemeKey = request.ThemeKey;
    theme.UpdatedByUserId = userId;
    theme.UpdatedAt = now;
    var updater = await db.Users.Where(item => item.Id == userId).Select(item => item.DisplayName).FirstAsync();
    var systemMessage = new ChatMessage { Id = Guid.NewGuid(), GroupId = groupId, UserId = userId, RecipientUserId = request.PeerUserId, Message = $"[theme:{request.ThemeKey}]{updater} đã đổi chủ đề cuộc trò chuyện", CreatedAt = now };
    db.ChatMessages.Add(systemMessage);
    await db.SaveChangesAsync();
    var dto = new ChatThemeDto(groupId, userA, userB, request.ThemeKey, userId, updater, now);
    if (request.PeerUserId.HasValue)
    {
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(userId)).SendAsync("chat.theme.changed", dto);
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(request.PeerUserId.Value)).SendAsync("chat.theme.changed", dto);
    }
    else await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("chat.theme.changed", dto);
    return Results.Ok(dto);
}).WithTags("Chat").WithName("UpdateChatTheme").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/messages", async (Guid groupId, SendChatMessageRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;

    var message = new ChatMessage { Id = Guid.NewGuid(), GroupId = groupId, UserId = currentUserId, Message = request.Message.Trim(), ReplyToMessageId = request.ReplyToMessageId, CreatedAt = DateTimeOffset.UtcNow };
    db.ChatMessages.Add(message);
    var recipientIds = await db.GroupMembers
        .Where(member => member.GroupId == groupId && member.UserId != currentUserId)
        .Select(member => member.UserId)
        .ToListAsync();
    AddMessageReads(db, message, recipientIds);
    await AddMessageNotifications(db, message, recipientIds, "Tin nhan moi", request.Message.Trim());
    await db.SaveChangesAsync();
    await db.Entry(message).Reference(item => item.User).LoadAsync();

    var dto = message.ToDto("sent");
    await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("chat.message.created", message.ToDto("received"));
    await SendUnreadCounts(realtime, db, recipientIds);
    return Results.Created($"/api/groups/{groupId}/chat/messages/{message.Id}", dto);
})
    .WithTags("Chat")
    .WithName("SendChatMessage")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/chat/private/{peerUserId:guid}/messages", async (Guid groupId, Guid peerUserId, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId) || !await IsGroupMember(db, groupId, peerUserId)) return Results.Forbid();

    var messages = await db.ChatMessages.Include(message => message.User)
        .Where(message => message.GroupId == groupId &&
            ((message.UserId == currentUserId && message.RecipientUserId == peerUserId) ||
             (message.UserId == peerUserId && message.RecipientUserId == currentUserId)) &&
             !db.ChatMessageHidden.Any(hidden => hidden.MessageId == message.Id && hidden.UserId == currentUserId))
        .OrderBy(message => message.CreatedAt)
        .ToListAsync();

    await MarkMessagesRead(db, messages.Select(message => message.Id), currentUserId, groupId, realtime);
    return Results.Ok(await BuildChatDtos(db, messages, currentUserId));
})
    .WithTags("Chat")
    .WithName("GetPrivateChatMessages")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/private/{peerUserId:guid}/messages", async (Guid groupId, Guid peerUserId, SendChatMessageRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId) || !await IsGroupMember(db, groupId, peerUserId)) return Results.Forbid();
    if (currentUserId == peerUserId) return Results.BadRequest(ErrorResponse.From("invalid_peer", "Cannot send a private message to yourself."));

    var validation = Validate(request);
    if (validation is not null) return validation;

    var message = new ChatMessage
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        UserId = currentUserId,
        RecipientUserId = peerUserId,
        Message = request.Message.Trim(),
        ReplyToMessageId = request.ReplyToMessageId,
        CreatedAt = DateTimeOffset.UtcNow
    };
    db.ChatMessages.Add(message);
    AddMessageReads(db, message, [peerUserId]);
    await AddMessageNotifications(db, message, [peerUserId], "Tin nhan rieng moi", request.Message.Trim());
    await db.SaveChangesAsync();
    await db.Entry(message).Reference(item => item.User).LoadAsync();

    var dto = message.ToDto("sent");
    await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(peerUserId)).SendAsync("chat.message.created", message.ToDto("received"));
    await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(currentUserId)).SendAsync("chat.message.created", dto);
    await SendUnreadCounts(realtime, db, [peerUserId]);
    return Results.Created($"/api/groups/{groupId}/chat/private/{peerUserId}/messages/{message.Id}", dto);
})
    .WithTags("Chat")
    .WithName("SendPrivateChatMessage")
    .RequireAuthorization();

app.MapPut("/api/chat/messages/{messageId:guid}/reaction", async (Guid messageId, ReactToMessageRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    var userId = GetCurrentUserId(principal);
    var message = await db.ChatMessages.FindAsync(messageId);
    if (message is null) return Results.NotFound(ErrorResponse.From("message_not_found", "Message was not found."));
    if (!await IsGroupMember(db, message.GroupId, userId)) return Results.Forbid();
    var reaction = await db.ChatReactions.FirstOrDefaultAsync(item => item.MessageId == messageId && item.UserId == userId);
    var previousEmoji = reaction?.Emoji;
    var active = true;
    if (reaction is null) db.ChatReactions.Add(new ChatReaction { Id = Guid.NewGuid(), MessageId = messageId, UserId = userId, Emoji = request.Emoji });
    else if (reaction.Emoji == request.Emoji) { db.ChatReactions.Remove(reaction); active = false; }
    else reaction.Emoji = request.Emoji;
    await db.SaveChangesAsync();
    if (previousEmoji is not null && previousEmoji != request.Emoji)
        await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(message.GroupId)).SendAsync("chat.message.mutated", new ChatMessageMutationDto(messageId, "reaction", userId, previousEmoji, false));
    await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(message.GroupId)).SendAsync("chat.message.mutated", new ChatMessageMutationDto(messageId, "reaction", userId, request.Emoji, active));
    return Results.NoContent();
}).WithTags("Chat").WithName("ReactToChatMessage").RequireAuthorization();

app.MapPut("/api/chat/messages/{messageId:guid}/pin", async (Guid messageId, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime) =>
{
    var userId = GetCurrentUserId(principal);
    var message = await db.ChatMessages.FindAsync(messageId);
    if (message is null) return Results.NotFound();
    if (!await IsGroupMember(db, message.GroupId, userId)) return Results.Forbid();
    var pin = await db.ChatMessagePins.FirstOrDefaultAsync(item => item.MessageId == messageId);
    var active = pin is null;
    if (pin is null) db.ChatMessagePins.Add(new ChatMessagePin { Id = Guid.NewGuid(), MessageId = messageId, UserId = userId, CreatedAt = DateTimeOffset.UtcNow });
    else db.ChatMessagePins.Remove(pin);
    await db.SaveChangesAsync();
    await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(message.GroupId)).SendAsync("chat.message.mutated", new ChatMessageMutationDto(messageId, "pin", userId, null, active));
    return Results.NoContent();
}).WithTags("Chat").WithName("ToggleChatMessagePin").RequireAuthorization();

app.MapDelete("/api/chat/messages/{messageId:guid}/me", async (Guid messageId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var message = await db.ChatMessages.FindAsync(messageId);
    if (message is null) return Results.NotFound();
    if (!await IsGroupMember(db, message.GroupId, userId)) return Results.Forbid();
    if (!await db.ChatMessageHidden.AnyAsync(item => item.MessageId == messageId && item.UserId == userId))
        db.ChatMessageHidden.Add(new ChatMessageHidden { Id = Guid.NewGuid(), MessageId = messageId, UserId = userId });
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Chat").WithName("HideChatMessageForMe").RequireAuthorization();

app.MapDelete("/api/chat/messages/{messageId:guid}/everyone", async (Guid messageId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var message = await db.ChatMessages.FindAsync(messageId);
    if (message is null) return Results.NotFound();
    if (message.UserId != userId) return Results.Forbid();
    message.IsRecalled = true;
    message.Message = string.Empty;
    db.ChatMedia.RemoveRange(db.ChatMedia.Where(item => item.MessageId == messageId));
    db.ChatReactions.RemoveRange(db.ChatReactions.Where(item => item.MessageId == messageId));
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Chat").WithName("RecallChatMessage").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/media", async (Guid groupId, HttpRequest request, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryAvatarService cloudinary, IHubContext<TapMoodRealtimeHub> realtime, CancellationToken cancellationToken) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!request.HasFormContentType) return Results.BadRequest(ErrorResponse.From("form_required", "Use multipart form data."));
    var form = await request.ReadFormAsync(cancellationToken);
    if (form.Files.Count is < 1 or > 10) return Results.BadRequest(ErrorResponse.From("media_count", "Choose between 1 and 10 files."));
    Guid? recipientId = Guid.TryParse(form["recipientUserId"], out var parsedRecipient) ? parsedRecipient : null;
    if (recipientId is not null && (!await IsGroupMember(db, groupId, recipientId.Value) || recipientId == userId)) return Results.Forbid();
    var allowedImages = new[] { "image/jpeg", "image/png", "image/webp", "image/heic", "image/heif" };
    var allowedVideos = new[] { "video/mp4", "video/quicktime" };
    var uploads = new List<(IFormFile File, CloudinaryAvatarService.ChatUpload Upload)>();
    foreach (var file in form.Files)
    {
        var video = allowedVideos.Contains(file.ContentType);
        if (!video && !allowedImages.Contains(file.ContentType)) return Results.BadRequest(ErrorResponse.From("media_type", "Unsupported image or video format."));
        if (file.Length > (video ? 100L : 10L) * 1024 * 1024) return Results.BadRequest(ErrorResponse.From("media_size", "A selected file is too large."));
        var upload = await cloudinary.UploadChatAsync(file, groupId, userId, cancellationToken);
        if (upload.Duration is > 180) return Results.BadRequest(ErrorResponse.From("video_duration", "Videos can be at most 3 minutes long."));
        uploads.Add((file, upload));
    }
    var text = form["message"].ToString().Trim();
    if (text.Length > 1000) return Results.BadRequest(ErrorResponse.From("message_length", "Message can be at most 1000 characters."));
    var message = new ChatMessage { Id = Guid.NewGuid(), GroupId = groupId, UserId = userId, RecipientUserId = recipientId, Message = text, ReplyToMessageId = Guid.TryParse(form["replyToMessageId"], out var replyId) ? replyId : null, CreatedAt = DateTimeOffset.UtcNow };
    db.ChatMessages.Add(message);
    foreach (var item in uploads) db.ChatMedia.Add(new ChatMedia { Id = Guid.NewGuid(), MessageId = message.Id, Url = item.Upload.Url, PublicId = item.Upload.PublicId, MediaType = item.Upload.MediaType, FileName = item.File.FileName, SizeBytes = item.Upload.SizeBytes });
    var recipients = recipientId is null ? await db.GroupMembers.Where(member => member.GroupId == groupId && member.UserId != userId).Select(member => member.UserId).ToListAsync() : new List<Guid> { recipientId.Value };
    AddMessageReads(db, message, recipients);
    await AddMessageNotifications(db, message, recipients, recipientId is null ? "Media mới trong nhóm" : "Media mới", text.Length == 0 ? "Đã gửi ảnh hoặc video" : text);
    await db.SaveChangesAsync();
    await db.Entry(message).Reference(item => item.User).LoadAsync(cancellationToken);
    var dto = (await BuildChatDtos(db, new List<ChatMessage> { message }, userId))[0];
    if (recipientId is null) await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("chat.message.created", dto, cancellationToken);
    else await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(recipientId.Value)).SendAsync("chat.message.created", dto, cancellationToken);
    await SendUnreadCounts(realtime, db, recipients);
    return Results.Created($"/api/chat/messages/{message.Id}", dto);
}).DisableAntiforgery().WithTags("Chat").WithName("SendChatMedia").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/settings", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    return Results.Ok((await GetGroupSettingsEntity(db, groupId)).ToDto());
})
    .WithTags("Settings")
    .WithName("GetGroupSettings")
    .RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/settings", async (Guid groupId, UpdateSettingsRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;

    var settings = await GetGroupSettingsEntity(db, groupId);
    settings.CheckInIntervalMinutes = request.CheckInIntervalMinutes;
    settings.SharePreciseLocation = request.SharePreciseLocation;
    settings.EnableNotifications = request.EnableNotifications;
    settings.AutoGenerateMoodSync = request.AutoGenerateMoodSync;
    settings.DailyVlogMergeTime = request.DailyVlogMergeTime.Trim();
    await db.SaveChangesAsync();

    return Results.Ok(settings.ToDto());
})
    .WithTags("Settings")
    .WithName("UpdateGroupSettings")
    .RequireAuthorization();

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

static Guid GetCurrentUserId(ClaimsPrincipal principal)
{
    var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier) ??
                  principal.FindFirstValue("sub");
    return Guid.TryParse(subject, out var userId)
        ? userId
        : TapMoodDbContext.CurrentUserId;
}

static Task<bool> IsGroupMember(TapMoodDbContext db, Guid groupId, Guid userId)
{
    return db.GroupMembers.AnyAsync(member => member.GroupId == groupId && member.UserId == userId);
}

static Task<bool> IsGroupLeader(TapMoodDbContext db, Guid groupId, Guid userId)
{
    return db.GroupMembers
        .Include(member => member.Role)
        .AnyAsync(member => member.GroupId == groupId &&
                            member.UserId == userId &&
                            member.Role != null &&
                            member.Role.IsLeader);
}

static void AddMessageReads(TapMoodDbContext db, ChatMessage message, IEnumerable<Guid> recipientIds)
{
    foreach (var recipientId in recipientIds.Distinct())
    {
        db.ChatMessageReads.Add(new ChatMessageRead
        {
            Id = Guid.NewGuid(),
            MessageId = message.Id,
            UserId = recipientId
        });
    }
}

static async Task AddMessageNotifications(TapMoodDbContext db, ChatMessage message, IEnumerable<Guid> recipientIds, string title, string body)
{
    var settings = await GetGroupSettingsEntity(db, message.GroupId);
    if (!settings.EnableNotifications) return;

    foreach (var recipientId in recipientIds.Distinct())
    {
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(),
            UserId = recipientId,
            Title = title,
            Body = body.Length > 180 ? $"{body[..180]}..." : body,
            IsRead = false,
            CreatedAt = DateTimeOffset.UtcNow
        });
    }
}

static async Task MarkMessagesRead(TapMoodDbContext db, IEnumerable<Guid> messageIds, Guid userId, Guid groupId, IHubContext<TapMoodRealtimeHub> realtime)
{
    var ids = messageIds.ToArray();
    if (ids.Length == 0) return;

    var reads = await db.ChatMessageReads
        .Where(read => read.UserId == userId && read.ReadAt == null && ids.Contains(read.MessageId))
        .ToListAsync();
    foreach (var read in reads)
    {
        read.ReadAt = DateTimeOffset.UtcNow;
    }

    if (reads.Count > 0)
    {
        await db.SaveChangesAsync();
        var reader = await db.Users.FindAsync(userId);
        var readAt = reads.Max(item => item.ReadAt) ?? DateTimeOffset.UtcNow;
        var receipt = new ChatReadReceiptDto(groupId, userId, reader?.DisplayName ?? string.Empty, reader?.AvatarUrl, reads.Select(item => item.MessageId).ToList(), readAt);
        await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("chat.messages.read", receipt);
    }
}

static async Task<List<ChatMessageDto>> BuildChatDtos(TapMoodDbContext db, List<ChatMessage> messages, Guid currentUserId)
{
    var ids = messages.Select(item => item.Id).ToArray();
    var media = await db.ChatMedia.Where(item => ids.Contains(item.MessageId)).ToListAsync();
    var reactions = await db.ChatReactions.Where(item => ids.Contains(item.MessageId)).ToListAsync();
    var pins = await db.ChatMessagePins.Where(item => ids.Contains(item.MessageId)).ToListAsync();
    var reads = await db.ChatMessageReads.Include(item => item.User)
        .Where(item => ids.Contains(item.MessageId) && item.ReadAt != null)
        .ToListAsync();
    return messages.Select(message => new ChatMessageDto(
        message.Id, message.GroupId, message.UserId, message.RecipientUserId,
        message.User?.DisplayName ?? string.Empty, message.Message, MessageStatus(message, currentUserId),
        message.CreatedAt, message.ReplyToMessageId, message.IsRecalled,
        media.Where(item => item.MessageId == message.Id).Select(item => new ChatMediaDto(item.Id, item.Url, item.MediaType, item.FileName, item.SizeBytes)).ToList(),
        reactions.Where(item => item.MessageId == message.Id).GroupBy(item => item.Emoji)
            .Select(group => new ChatReactionDto(group.Key, group.Count(), group.Any(item => item.UserId == currentUserId))).ToList(),
        pins.Any(item => item.MessageId == message.Id), pins.Any(item => item.MessageId == message.Id && item.UserId == currentUserId),
        reads.Where(item => item.MessageId == message.Id)
            .Select(item => new ChatReadByDto(item.UserId, item.User?.DisplayName ?? string.Empty, item.User?.AvatarUrl, item.ReadAt!.Value)).ToList(),
        message.User?.AvatarUrl
    )).ToList();
}

static string MessageStatus(ChatMessage message, Guid currentUserId)
{
    return message.UserId == currentUserId ? "sent" : "received";
}

static async Task SendUnreadCounts(IHubContext<TapMoodRealtimeHub> realtime, TapMoodDbContext db, IEnumerable<Guid> userIds)
{
    foreach (var userId in userIds.Distinct())
    {
        var count = await db.ChatMessageReads.CountAsync(read => read.UserId == userId && read.ReadAt == null);
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(userId)).SendAsync("chat.unread.changed", new UnreadCountDto(count));
    }
}

static string BuildInviteUrl(HttpContext http, string token)
{
    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var mode = configuration["App:InviteLinkMode"] ?? "scheme";
    if (string.Equals(mode, "scheme", StringComparison.OrdinalIgnoreCase))
    {
        var scheme = configuration["App:DeepLinkScheme"] ?? "tapmood";
        return $"{scheme}://invite/{token}";
    }

    var baseUrl = configuration["App:PublicBaseUrl"];
    if (string.IsNullOrWhiteSpace(baseUrl))
    {
        baseUrl = $"{http.Request.Scheme}://{http.Request.Host}";
    }

    return $"{baseUrl.TrimEnd('/')}/invite/{token}";
}

static void SetAuthCookie(HttpContext http, string token)
{
    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var cookieName = configuration["Jwt:CookieName"] ?? "tapmood.jwt";
    var sameSiteValue = configuration["Jwt:CookieSameSite"] ?? "Lax";
    var sameSite = Enum.TryParse<SameSiteMode>(sameSiteValue, true, out var parsedSameSite)
        ? parsedSameSite
        : SameSiteMode.Lax;
    var secure = bool.TryParse(configuration["Jwt:CookieSecure"], out var parsedSecure)
        ? parsedSecure
        : http.Request.IsHttps;
    var domain = configuration["Jwt:CookieDomain"];

    http.Response.Cookies.Append(cookieName, token, new CookieOptions
    {
        HttpOnly = true,
        Secure = secure,
        SameSite = sameSite,
        Domain = string.IsNullOrWhiteSpace(domain) ? null : domain,
        Path = "/",
        Expires = DateTimeOffset.UtcNow.AddDays(30)
    });
}

static void ClearAuthCookie(HttpContext http)
{
    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var cookieName = configuration["Jwt:CookieName"] ?? "tapmood.jwt";
    var domain = configuration["Jwt:CookieDomain"];
    http.Response.Cookies.Delete(cookieName, new CookieOptions
    {
        Domain = string.IsNullOrWhiteSpace(domain) ? null : domain,
        Path = "/"
    });
}

static async Task BackfillDevPasswords(TapMoodDbContext db)
{
    var users = await db.Users
        .Where(user => user.PasswordHash == "" || user.PasswordHash == "-")
        .ToListAsync();
    if (users.Count == 0) return;

    foreach (var user in users)
    {
        user.PasswordHash = PasswordHasher.Hash("password");
        user.AuthProvider = string.IsNullOrWhiteSpace(user.AuthProvider)
            ? "password"
            : user.AuthProvider;
    }

    await db.SaveChangesAsync();
}

static async Task<Dictionary<Guid, int>> GetTodayCheckInCounts(TapMoodDbContext db)
{
    var (today, tomorrow) = TodayRange();
    return await db.CheckIns
        .Where(checkIn => checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .GroupBy(checkIn => checkIn.GroupId)
        .Select(group => new { GroupId = group.Key, Count = group.Select(checkIn => checkIn.UserId).Distinct().Count() })
        .ToDictionaryAsync(item => item.GroupId, item => item.Count);
}

static async Task<AppSettings> GetGroupSettingsEntity(TapMoodDbContext db, Guid groupId)
{
    var settings = await db.AppSettings.FirstOrDefaultAsync(item => item.GroupId == groupId);
    if (settings is not null) return settings;

    settings = new AppSettings
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        CheckInIntervalMinutes = 120,
        SharePreciseLocation = true,
        EnableNotifications = true,
        AutoGenerateMoodSync = true,
        DailyVlogMergeTime = "22:00"
    };
    db.AppSettings.Add(settings);
    await db.SaveChangesAsync();
    return settings;
}

static CheckInStatusDto BuildCheckInStatus(Guid groupId, AppSettings settings)
{
    var nextCheckIn = DateTimeOffset.UtcNow.AddMinutes(24);
    return new CheckInStatusDto(
        groupId,
        nextCheckIn,
        24,
        settings.CheckInIntervalMinutes,
        "Quay video 3 giây để cập nhật vị trí, mood và thêm một mảnh vào vlog ngày hôm nay.");
}

static async Task<List<CheckInPostDto>> BuildCheckInPosts(TapMoodDbContext db, Guid groupId, List<CheckIn> checkIns, Guid currentUserId)
{
    var ids = checkIns.Select(item => item.Id).ToArray();
    var nicknames = await db.GroupMembers.Where(item => item.GroupId == groupId).ToDictionaryAsync(item => item.UserId, item => item.Nickname);
    var reactions = await db.CheckInReactions.Where(item => ids.Contains(item.CheckInId)).ToListAsync();
    var allComments = await db.CheckInComments.Include(item => item.User).Where(item => ids.Contains(item.CheckInId)).OrderByDescending(item => item.CreatedAt).ToListAsync();
    return checkIns.Select(checkIn =>
    {
        var shared = checkIn.User?.ShareLocationOnVlogMap == true && checkIn.Latitude.HasValue && checkIn.Longitude.HasValue;
        var checkInReactions = reactions.Where(item => item.CheckInId == checkIn.Id).GroupBy(item => item.Emoji)
            .Select(group => new CheckInReactionDto(group.Key, group.Count(), group.Any(item => item.UserId == currentUserId))).ToList();
        var comments = allComments.Where(item => item.CheckInId == checkIn.Id).ToList();
        var latest = comments.Take(3).Select(item => new CheckInCommentDto(item.Id, item.UserId, item.User?.DisplayName ?? string.Empty, item.User?.AvatarUrl, item.Content, item.CreatedAt, item.UserId == currentUserId)).ToList();
        return new CheckInPostDto(checkIn.Id, checkIn.GroupId, checkIn.UserId, checkIn.User?.DisplayName ?? string.Empty,
            nicknames.GetValueOrDefault(checkIn.UserId) ?? string.Empty, checkIn.User?.AvatarUrl, checkIn.Mood, checkIn.Note ?? string.Empty,
            shared ? checkIn.PlaceName : null, checkIn.VideoUrl, checkIn.CreatedAt, shared, shared ? checkIn.Latitude : null, shared ? checkIn.Longitude : null,
            checkIn.UserId == currentUserId, checkInReactions, comments.Count, latest);
    }).ToList();
}

static async Task<VlogMapDto> BuildVlogMap(TapMoodDbContext db, Guid groupId)
{
    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .OrderBy(checkIn => checkIn.CreatedAt)
        .ToListAsync();
    var nicknames = await db.GroupMembers.Where(member => member.GroupId == groupId)
        .ToDictionaryAsync(member => member.UserId, member => member.Nickname);

    var stops = checkIns.Select(checkIn => new VlogMapStopDto(
        checkIn.Id,
        checkIn.UserId,
        checkIn.User?.DisplayName ?? string.Empty,
        nicknames.GetValueOrDefault(checkIn.UserId) ?? string.Empty,
        checkIn.User?.AvatarUrl,
        checkIn.User?.ShareLocationOnVlogMap == true ? checkIn.PlaceName : null,
        checkIn.Note ?? string.Empty,
        checkIn.Mood,
        checkIn.VideoUrl,
        checkIn.User?.ShareLocationOnVlogMap == true ? checkIn.Latitude : null,
        checkIn.User?.ShareLocationOnVlogMap == true ? checkIn.Longitude : null,
        checkIn.CreatedAt,
        checkIn.User?.ShareLocationOnVlogMap == true && checkIn.Latitude.HasValue && checkIn.Longitude.HasValue)).ToList();

    var distance = stops
        .Where(stop => stop.IsLocationShared)
        .GroupBy(stop => stop.UserId)
        .Sum(group => EstimateDistanceKm(group.OrderBy(stop => stop.CheckedInAt).ToList()));
    return new VlogMapDto(groupId, DateTimeOffset.UtcNow.Date, stops.Count, Math.Round(distance, 1), stops);
}

static async Task<MoodSyncDto> BuildMoodSync(TapMoodDbContext db, Guid groupId, AppSettings settings, GeminiMoodAssistantService moodAssistant, bool generated = false)
{
    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .ToListAsync();
    var moods = checkIns.Select(checkIn => checkIn.Mood).Distinct().DefaultIfEmpty(MoodType.Neutral).ToArray();

    var fallbackSummary = checkIns.Count == 0
        ? "Nhóm chưa có check-in mới. MoodSync sẽ cập nhật khi có dữ liệu."
        : $"Nhóm đang có {checkIns.Count} check-in hôm nay, mood nổi bật: {string.Join(", ", moods)}.";
    var aiSummary = await moodAssistant.CreateInsightAsync(checkIns);

    return new MoodSyncDto(
        groupId,
        DateTimeOffset.UtcNow.Date,
        generated ? "Trợ lý MoodSync đã cập nhật" : "Trợ lý MoodSync",
        aiSummary ?? fallbackSummary,
        moods,
        settings.DailyVlogMergeTime,
        DateTimeOffset.UtcNow);
}

static async Task<DailyLogDto> BuildDailyLog(TapMoodDbContext db, Guid groupId, AppSettings settings)
{
    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .OrderBy(checkIn => checkIn.CreatedAt)
        .ToListAsync();

    var items = checkIns.Select(checkIn => new DailyLogItemDto(
        checkIn.Id,
        checkIn.CreatedAt,
        $"{checkIn.User?.DisplayName ?? "Thành viên"} đã check-in",
        $"Video 3 giây · {checkIn.Mood} · {checkIn.Note ?? "Không có lời nhắn"}",
        DailyLogType.CheckIn,
        checkIn.Mood)).ToList();

    return new DailyLogDto(groupId, DateTimeOffset.UtcNow.Date, settings.DailyVlogMergeTime, items.OrderBy(item => item.Time).ToList());
}
static (DateTimeOffset Today, DateTimeOffset Tomorrow) TodayRange()
{
    var today = DateTimeOffset.UtcNow.Date;
    return (today, today.AddDays(1));
}

static double EstimateDistanceKm(IReadOnlyList<VlogMapStopDto> stops)
{
    if (stops.Count < 2) return 0;

    var distance = 0d;
    for (var index = 1; index < stops.Count; index++)
    {
        var previous = stops[index - 1];
        var current = stops[index];
        if (!previous.Latitude.HasValue || !previous.Longitude.HasValue || !current.Latitude.HasValue || !current.Longitude.HasValue) continue;
        distance += Haversine(previous.Latitude.Value, previous.Longitude.Value, current.Latitude.Value, current.Longitude.Value);
    }

    return distance;
}

static double Haversine(double lat1, double lon1, double lat2, double lon2)
{
    const double radiusKm = 6371;
    var dLat = DegreesToRadians(lat2 - lat1);
    var dLon = DegreesToRadians(lon2 - lon1);
    var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
            Math.Cos(DegreesToRadians(lat1)) * Math.Cos(DegreesToRadians(lat2)) *
            Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
    var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    return radiusKm * c;
}

static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
