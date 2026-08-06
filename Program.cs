using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http.Features;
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
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = ChatMediaPolicy.MaxRequestBytes;
    options.MemoryBufferThreshold = 1024 * 1024;
});
builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = ChatMediaPolicy.MaxRequestBytes);

builder.Services.AddDbContext<TapMoodDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("TapMoodDb")));
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddSingleton<AuthSessionService>();
builder.Services.AddSingleton<PhoneOtpService>();
builder.Services.AddScoped<GroupAuthorizationService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<AccountLifecycleService>();
builder.Services.AddHostedService<AccountRetentionWorker>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<IGoogleIdTokenVerifier, GoogleIdTokenVerifier>();
builder.Services.AddSingleton<CloudinaryMediaService>();
builder.Services.AddSingleton<MediaProcessingService>();
builder.Services.AddHttpClient<KlipyGifService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddHostedService<PendingMediaCleanupService>();
builder.Services.AddSingleton<ChatMediaJobQueue>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<ChatMediaJobQueue>());
builder.Services.AddScoped<ChatVideoUploadService>();
builder.Services.AddHostedService<ChatVideoUploadCleanupService>();
builder.Services.AddHttpClient<GeminiMoodAssistantService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddHttpClient<IAiChatAssistant, GeminiAiChatAssistant>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddScoped<AiChatOrchestrator>();
builder.Services.AddHostedService<PushNotificationWorker>();
builder.Services.AddHostedService<CheckInReminderWorker>();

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
            },
            OnTokenValidated = async context =>
            {
                var subject = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) ??
                              context.Principal?.FindFirstValue("sub");
                var versionClaim = context.Principal?.FindFirstValue("token_version");
                if (!Guid.TryParse(subject, out var userId) ||
                    !int.TryParse(versionClaim, out var tokenVersion))
                {
                    context.Fail("Invalid account session.");
                    return;
                }
                var db = context.HttpContext.RequestServices.GetRequiredService<TapMoodDbContext>();
                var valid = await db.Users.AnyAsync(user =>
                    user.Id == userId &&
                    user.DeletedAt == null &&
                    user.PurgedAt == null &&
                    user.TokenVersion == tokenVersion);
                if (!valid) context.Fail("Account session is no longer active.");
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
app.MapChatVideoUploadEndpoints();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
    await DatabaseBootstrap.InitializeAsync(
        db,
        app.Configuration,
        app.Environment,
        app.Logger);
    await BackfillDevPasswords(db);
}

app.UseCors("TapMoodUi");
app.UseMiddleware<MediaExceptionMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapGet("/api/health", () => new HealthResponse("ok", DateTimeOffset.UtcNow))
    .WithTags("System")
    .WithName("GetHealth");

app.MapGet("/api/health/media", async (CloudinaryMediaService cloudinary, MediaProcessingService processor, CancellationToken cancellationToken) =>
{
    var ffmpeg = await processor.IsAvailableAsync(cancellationToken);
    return Results.Ok(new
    {
        status = cloudinary.IsConfigured && ffmpeg ? "ok" : "unavailable",
        cloudinaryConfigured = cloudinary.IsConfigured,
        ffmpegAvailable = ffmpeg
    });
}).WithTags("System").WithName("GetMediaHealth");

app.MapHub<TapMoodRealtimeHub>("/hubs/realtime").RequireAuthorization();

app.MapPost("/api/auth/register", async (RegisterRequest request, HttpContext http, TapMoodDbContext db, AuthSessionService sessions) =>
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
    var result = await sessions.CreateAsync(user, http, db);
    SetAuthCookies(http, result);
    return Results.Ok(ClientAuthResult(http, result));
})
    .WithTags("Auth")
    .WithName("Register")
    .AllowAnonymous();

app.MapPost("/api/auth/login", async (LoginRequest request, HttpContext http, TapMoodDbContext db, AuthSessionService sessions) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;

    var identifier = request.Email.Trim().ToLowerInvariant();
    var user = await db.Users.FirstOrDefaultAsync(user => user.Email == identifier || user.Username == identifier);
    if (user is null || string.IsNullOrWhiteSpace(user.PasswordHash) || !PasswordHasher.Verify(request.Password, user.PasswordHash))
    {
        return Results.Unauthorized();
    }
    if (user.DeletedAt is not null)
        return Results.Conflict(ErrorResponse.From(
            "account_deleted", "Account is pending deletion and must be restored first."));

    var result = await sessions.CreateAsync(user, http, db);
    SetAuthCookies(http, result);
    return Results.Ok(ClientAuthResult(http, result));
})
    .WithTags("Auth")
    .WithName("Login")
    .AllowAnonymous();

app.MapGet("/api/auth/google/config", (IGoogleIdTokenVerifier google) =>
    Results.Ok(new { configured = google.IsConfigured }))
    .WithTags("Auth")
    .WithName("GetGoogleLoginConfig")
    .AllowAnonymous();

app.MapPost("/api/auth/google", async (
    GoogleLoginRequest request,
    HttpContext http,
    TapMoodDbContext db,
    AuthSessionService sessions,
    AccountLifecycleService lifecycle,
    IGoogleIdTokenVerifier google,
    CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!google.IsConfigured)
    {
        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Google Sign-In is not configured",
            detail: "Configure Google__ClientId or Google__ClientIds on the server.");
    }

    var identity = await google.VerifyAsync(request.IdToken, cancellationToken);
    if (identity is null)
    {
        return Results.Unauthorized();
    }

    var user = await db.Users.FirstOrDefaultAsync(
        item => item.GoogleSubject == identity.Subject,
        cancellationToken);
    if (user is null)
    {
        user = await db.Users.FirstOrDefaultAsync(
            item => item.Email == identity.Email,
            cancellationToken);
        if (user?.GoogleSubject is not null &&
            user.GoogleSubject != identity.Subject)
        {
            return Results.Conflict(ErrorResponse.From(
                "google_identity_conflict",
                "This email is already linked to another Google identity."));
        }
        if (user is not null && !identity.IsAuthoritativeEmail)
        {
            return Results.Conflict(ErrorResponse.From(
                "google_account_link_required",
                "This email must be linked after signing in with the existing account."));
        }
    }

    if (user is null)
    {
        var displayName = identity.DisplayName[..Math.Min(
            identity.DisplayName.Length,
            80)];
        user = new User
        {
            Id = Guid.NewGuid(),
            DisplayName = displayName,
            Email = identity.Email,
            Initial = displayName[..1].ToUpperInvariant(),
            AvatarUrl = identity.PictureUrl?[..Math.Min(
                identity.PictureUrl.Length,
                400)],
            PasswordHash = "-",
            AuthProvider = "google",
            GoogleSubject = identity.Subject,
            Language = NormalizeGoogleLocale(identity.Locale)
        };
        db.Users.Add(user);
    }
    else
    {
        if (user.DeletedAt is not null)
        {
            try { await lifecycle.RestoreAsync(user, db, cancellationToken); }
            catch (InvalidOperationException error)
            {
                return Results.Conflict(ErrorResponse.From("restore_window_expired", error.Message));
            }
        }
        user.GoogleSubject ??= identity.Subject;
        if (!user.AuthProvider.Split(',').Contains(
                "google",
                StringComparer.OrdinalIgnoreCase))
        {
            user.AuthProvider = $"{user.AuthProvider},google";
        }
        user.AvatarUrl ??= identity.PictureUrl?[..Math.Min(
            identity.PictureUrl.Length,
            400)];
    }
    await db.SaveChangesAsync(cancellationToken);

    var result = await sessions.CreateAsync(user, http, db, cancellationToken);
    SetAuthCookies(http, result);
    return Results.Ok(ClientAuthResult(http, result));
})
    .WithTags("Auth")
    .WithName("GoogleLogin")
    .AllowAnonymous();

app.MapPost("/api/auth/refresh", async (
    RefreshTokenRequest request,
    HttpContext http,
    TapMoodDbContext db,
    AuthSessionService sessions,
    CancellationToken cancellationToken) =>
{
    var refreshToken = GetRefreshToken(http, request.RefreshToken);
    if (string.IsNullOrWhiteSpace(refreshToken)) return Results.Unauthorized();
    var result = await sessions.RotateAsync(refreshToken, http, db, cancellationToken);
    if (result is null)
    {
        ClearAuthCookies(http);
        return Results.Unauthorized();
    }
    SetAuthCookies(http, result);
    return Results.Ok(ClientAuthResult(http, result));
}).WithTags("Auth").WithName("RefreshAuthSession").AllowAnonymous();

app.MapPost("/api/auth/logout", async (
    LogoutRequest? request,
    HttpContext http,
    TapMoodDbContext db,
    AuthSessionService sessions,
    CancellationToken cancellationToken) =>
{
    var refreshToken = GetRefreshToken(http, request?.RefreshToken);
    if (!string.IsNullOrWhiteSpace(refreshToken))
        await sessions.RevokeAsync(refreshToken, request?.AllSessions == true, db, cancellationToken);
    ClearAuthCookies(http);
    return Results.NoContent();
})
    .WithTags("Auth")
    .WithName("Logout")
    .AllowAnonymous();

app.MapGet("/api/auth/session", async (ClaimsPrincipal principal, HttpContext http, TapMoodDbContext db) =>
{
    if (principal.Identity?.IsAuthenticated != true)
    {
        return Results.NoContent();
    }

    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));

    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var cookieName = configuration["Jwt:CookieName"] ?? "tapmood.jwt";
    var token = http.Request.Headers.Authorization.ToString()
        .Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
    if (string.IsNullOrWhiteSpace(token))
        http.Request.Cookies.TryGetValue(cookieName, out token);
    return string.IsNullOrWhiteSpace(token)
        ? Results.NoContent()
        : Results.Ok(new AuthResultDto(token, user.ToDto()));
})
    .WithTags("Auth")
    .WithName("GetAuthSession")
    .AllowAnonymous();

app.MapPost("/api/auth/phone/request-otp", async (
    RequestPhoneOtpRequest request,
    TapMoodDbContext db,
    PhoneOtpService otp,
    CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var (challenge, dispatch) = await otp.RequestAsync(request.PhoneNumber, db, cancellationToken);
    if (!dispatch.Sent)
    {
        var status = dispatch.Error == "otp_rate_limited"
            ? StatusCodes.Status429TooManyRequests
            : StatusCodes.Status503ServiceUnavailable;
        return Results.Json(ErrorResponse.From(dispatch.Error!, "Unable to send OTP."), statusCode: status);
    }
    return Results.Ok(new PhoneOtpRequestedDto(challenge.ExpiresAt, dispatch.DevelopmentCode));
}).WithTags("Auth").WithName("RequestPhoneOtp").AllowAnonymous();

app.MapPost("/api/auth/phone/verify-otp", async (
    VerifyPhoneOtpRequest request,
    HttpContext http,
    TapMoodDbContext db,
    PhoneOtpService otp,
    AuthSessionService sessions,
    AccountLifecycleService lifecycle,
    CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!await otp.VerifyAsync(request.PhoneNumber, request.Code, db, cancellationToken))
        return Results.Unauthorized();
    var user = await db.Users.SingleOrDefaultAsync(
        item => item.PhoneNumber == request.PhoneNumber, cancellationToken);
    if (user is null)
    {
        var suffix = request.PhoneNumber[^4..];
        user = new User
        {
            Id = Guid.NewGuid(),
            DisplayName = $"TapMood {suffix}",
            Email = $"phone-{Guid.NewGuid():N}@phone.tapmood.local",
            Initial = "T",
            PhoneNumber = request.PhoneNumber,
            PhoneVerified = true,
            PasswordHash = "-",
            AuthProvider = "phone"
        };
        db.Users.Add(user);
    }
    else
    {
        if (user.DeletedAt is not null)
        {
            try { await lifecycle.RestoreAsync(user, db, cancellationToken); }
            catch (InvalidOperationException error)
            {
                return Results.Conflict(ErrorResponse.From("restore_window_expired", error.Message));
            }
        }
        user.PhoneVerified = true;
        if (!user.AuthProvider.Split(',').Contains("phone", StringComparer.OrdinalIgnoreCase))
            user.AuthProvider = $"{user.AuthProvider},phone";
    }
    await db.SaveChangesAsync(cancellationToken);
    var result = await sessions.CreateAsync(user, http, db, cancellationToken);
    SetAuthCookies(http, result);
    return Results.Ok(ClientAuthResult(http, result));
}).WithTags("Auth").WithName("VerifyPhoneOtp").AllowAnonymous();

app.MapPost("/api/auth/restore", async (
    RestoreAccountRequest request,
    HttpContext http,
    TapMoodDbContext db,
    AccountLifecycleService lifecycle,
    AuthSessionService sessions,
    CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var identifier = request.Identifier.Trim().ToLowerInvariant();
    var user = await db.Users.SingleOrDefaultAsync(item =>
        item.Email == identifier || item.Username == identifier, cancellationToken);
    if (user is null || user.DeletedAt is null ||
        string.IsNullOrWhiteSpace(user.PasswordHash) ||
        !PasswordHasher.Verify(request.Password, user.PasswordHash))
        return Results.Unauthorized();
    try { await lifecycle.RestoreAsync(user, db, cancellationToken); }
    catch (InvalidOperationException error)
    {
        return Results.Conflict(ErrorResponse.From("restore_window_expired", error.Message));
    }
    var result = await sessions.CreateAsync(user, http, db, cancellationToken);
    SetAuthCookies(http, result);
    return Results.Ok(ClientAuthResult(http, result));
}).WithTags("Auth").WithName("RestoreAccount").AllowAnonymous();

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

app.MapPut("/api/me/status", async (
    UpdateStatusRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    IHubContext<TapMoodRealtimeHub> realtime) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var allowed = new[] { "online", "idle", "dnd", "invisible" };
    if (!allowed.Contains(request.ActivityStatus, StringComparer.OrdinalIgnoreCase))
        return Results.BadRequest(ErrorResponse.From("invalid_activity_status", "Activity status is not supported."));
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    user.StatusNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
    user.ActivityStatus = request.ActivityStatus.ToLowerInvariant();
    user.ActivityStatusExpiresAt = string.IsNullOrWhiteSpace(user.StatusNote)
        ? null
        : request.ExpiresAt ?? DateTimeOffset.UtcNow.AddDays(1);
    user.HideActiveStatus = user.ActivityStatus == "invisible";
    user.LastActiveAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    var visible = user.ActivityStatus != "invisible" && !user.HideActiveStatus;
    var groupIds = await db.GroupMembers
        .Where(member => member.UserId == user.Id)
        .Select(member => member.GroupId)
        .ToListAsync();
    foreach (var groupId in groupIds)
        await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId))
            .SendAsync(
                "chat.presence.changed",
                new PresenceDto(
                    user.Id,
                    visible,
                    visible ? user.LastActiveAt : null,
                    visible));
    return Results.Ok(user.ToDto());
}).WithTags("Users").WithName("UpdateMyStatus").RequireAuthorization();

app.MapPost("/api/me/heartbeat", async (ClaimsPrincipal principal, TapMoodDbContext db, CancellationToken cancellationToken) =>
{
    var user = await db.Users.FindAsync([GetCurrentUserId(principal)], cancellationToken);
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    user.LastActiveAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(new HeartbeatDto(user.LastActiveAt.Value, user.ActivityStatus));
}).WithTags("Users").WithName("Heartbeat").RequireAuthorization();

app.MapGet("/api/me/export", async (
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    CancellationToken cancellationToken) =>
{
    var userId = GetCurrentUserId(principal);
    var user = await db.Users.FindAsync([userId], cancellationToken);
    if (user is null) return Results.NotFound();
    var memberships = await db.GroupMembers
        .Where(item => item.UserId == userId)
        .Select(item => new
        {
            item.GroupId, item.Nickname, item.StatusText, item.Mood,
            item.RoleId
        }).ToListAsync(cancellationToken);
    var checkIns = await db.CheckIns.Where(item => item.UserId == userId)
        .Select(item => new
        {
            item.Id, item.GroupId, item.Mood, item.PlaceName,
            item.Latitude, item.Longitude, item.Note, item.VideoUrl, item.CreatedAt
        }).ToListAsync(cancellationToken);
    var messages = await db.ChatMessages.Where(item =>
            item.UserId == userId || item.RecipientUserId == userId)
        .Select(item => new
        {
            item.Id, item.GroupId, item.UserId, item.RecipientUserId,
            item.Message, item.CreatedAt, item.IsRecalled
        }).ToListAsync(cancellationToken);
    var reportEntities = await db.ContentReports
        .Where(item => item.ReporterUserId == userId)
        .ToListAsync(cancellationToken);
    var reports = reportEntities.Select(ToReportDto).ToList();
    return Results.Ok(new
    {
        format = "tapmood-personal-data-v1",
        exportedAt = DateTimeOffset.UtcNow,
        profile = user.ToDto(),
        memberships,
        checkIns,
        messages,
        reports
    });
}).WithTags("Privacy").WithName("ExportPersonalData").RequireAuthorization();

app.MapDelete("/api/me", async (
    [FromBody] DeleteAccountRequest request,
    ClaimsPrincipal principal,
    HttpContext http,
    TapMoodDbContext db,
    AccountLifecycleService lifecycle,
    AuditService audit,
    CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var userId = GetCurrentUserId(principal);
    var user = await db.Users.FindAsync([userId], cancellationToken);
    if (user is null) return Results.NotFound();
    if (user.DeletedAt is not null)
        return Results.Conflict(ErrorResponse.From("account_already_deleted", "Account is already pending deletion."));
    audit.Record(db, userId, "account.deletion_scheduled", "user", userId);
    var result = await lifecycle.ScheduleDeletionAsync(user, db, cancellationToken);
    ClearAuthCookies(http);
    return Results.Ok(result);
}).WithTags("Privacy").WithName("ScheduleAccountDeletion").RequireAuthorization();

app.MapGet("/api/privacy/retention-policy", (
    AccountLifecycleService lifecycle) => Results.Ok(lifecycle.Policy))
    .WithTags("Privacy").WithName("GetRetentionPolicy").RequireAuthorization();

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

app.MapPost("/api/me/avatar", async (IFormFile file, ClaimsPrincipal principal, CloudinaryMediaService cloudinary, MediaProcessingService mediaProcessor, TapMoodDbContext db, CancellationToken cancellationToken) =>
{
    if (!cloudinary.IsConfigured)
        return Results.Problem(statusCode: 503, title: "Cloudinary is not configured", extensions: new Dictionary<string, object?> { ["code"] = "cloudinary_not_configured" });
    var user = await db.Users.FindAsync(GetCurrentUserId(principal));
    if (user is null) return Results.NotFound(ErrorResponse.From("user_not_found", "Current user was not found."));
    try
    {
        await using var optimized = await mediaProcessor.ProcessAsync(file, MediaPurpose.Avatar, cancellationToken);
        var previousPublicId = user.AvatarPublicId;
        var upload = await cloudinary.UploadAsync(optimized, $"tapmood/avatars/{user.Id:N}", false, cancellationToken);
        user.AvatarUrl = upload.Url;
        user.AvatarPublicId = upload.PublicId;
        if (!string.IsNullOrWhiteSpace(previousPublicId) && previousPublicId != upload.PublicId)
            await cloudinary.DeleteAsync(previousPublicId, "image", cancellationToken);
    }
    catch (MediaProcessingException error)
    {
        return Results.BadRequest(ErrorResponse.From(error.Code, error.Message));
    }
    user.AvatarPreset = null;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(new AvatarUploadDto(user.AvatarUrl!));
})
    .DisableAntiforgery()
    .WithTags("Users")
    .WithName("UploadAvatar")
    .RequireAuthorization();

app.MapGet("/api/me/blocks", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var users = await db.UserBlocks
        .Where(item => item.BlockerUserId == userId)
        .Join(db.Users, block => block.BlockedUserId, user => user.Id,
            (_, user) => user.ToDto())
        .ToListAsync();
    return Results.Ok(users);
}).WithTags("Safety").WithName("GetBlockedUsers").RequireAuthorization();

app.MapPost("/api/me/blocks", async (
    BlockUserRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    AuditService audit) =>
{
    var userId = GetCurrentUserId(principal);
    if (request.UserId == userId)
        return Results.BadRequest(ErrorResponse.From("cannot_block_self", "You cannot block yourself."));
    if (!await db.Users.AnyAsync(item => item.Id == request.UserId)) return Results.NotFound();
    if (!await db.UserBlocks.AnyAsync(item =>
            item.BlockerUserId == userId && item.BlockedUserId == request.UserId))
    {
        db.UserBlocks.Add(new UserBlock
        {
            Id = Guid.NewGuid(), BlockerUserId = userId,
            BlockedUserId = request.UserId, CreatedAt = DateTimeOffset.UtcNow
        });
        audit.Record(db, userId, "user.blocked", "user", request.UserId);
        await db.SaveChangesAsync();
    }
    return Results.NoContent();
}).WithTags("Safety").WithName("BlockUser").RequireAuthorization();

app.MapDelete("/api/me/blocks/{blockedUserId:guid}", async (
    Guid blockedUserId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    AuditService audit) =>
{
    var userId = GetCurrentUserId(principal);
    var block = await db.UserBlocks.SingleOrDefaultAsync(item =>
        item.BlockerUserId == userId && item.BlockedUserId == blockedUserId);
    if (block is null) return Results.NotFound();
    db.UserBlocks.Remove(block);
    audit.Record(db, userId, "user.unblocked", "user", blockedUserId);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Safety").WithName("UnblockUser").RequireAuthorization();

app.MapPost("/api/reports", async (
    CreateReportRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    AuditService audit) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var reporterId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, request.GroupId, reporterId)) return Results.Forbid();
    var report = new ContentReport
    {
        Id = Guid.NewGuid(), GroupId = request.GroupId, ReporterUserId = reporterId,
        ReportedUserId = request.ReportedUserId, TargetType = request.TargetType,
        TargetId = request.TargetId, Reason = request.Reason.Trim(),
        Details = request.Details?.Trim(), CreatedAt = DateTimeOffset.UtcNow
    };
    db.ContentReports.Add(report);
    audit.Record(db, reporterId, "report.created", request.TargetType,
        request.TargetId ?? request.ReportedUserId, request.GroupId,
        new { reportId = report.Id, report.Reason });
    await db.SaveChangesAsync();
    return Results.Created($"/api/groups/{request.GroupId}/reports/{report.Id}", ToReportDto(report));
}).WithTags("Safety").WithName("CreateContentReport").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/reports", async (
    Guid groupId,
    string? status,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(
            db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var query = db.ContentReports.Where(item => item.GroupId == groupId);
    if (!string.IsNullOrWhiteSpace(status)) query = query.Where(item => item.Status == status);
    return Results.Ok((await query.OrderByDescending(item => item.CreatedAt).ToListAsync())
        .Select(ToReportDto).ToList());
}).WithTags("Moderation").WithName("GetContentReports").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/reports/{reportId:guid}", async (
    Guid groupId,
    Guid reportId,
    ResolveReportRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var report = await db.ContentReports.SingleOrDefaultAsync(
        item => item.Id == reportId && item.GroupId == groupId);
    if (report is null) return Results.NotFound();
    report.Status = request.Status;
    report.ResolutionNote = request.Note?.Trim();
    report.ResolvedAt = DateTimeOffset.UtcNow;
    report.ResolvedByUserId = actorId;
    audit.Record(db, actorId, $"report.{request.Status}", "report", reportId, groupId);
    await db.SaveChangesAsync();
    return Results.Ok(ToReportDto(report));
}).WithTags("Moderation").WithName("ResolveContentReport").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/audit-logs", async (
    Guid groupId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(
            db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var logs = await db.AuditLogs.Where(item => item.GroupId == groupId)
        .OrderByDescending(item => item.CreatedAt).Take(200).ToListAsync();
    return Results.Ok(logs.Select(item => new AuditLogDto(
        item.Id, item.GroupId, item.ActorUserId, item.Action, item.TargetType,
        item.TargetId, item.MetadataJson, item.CreatedAt)).ToList());
}).WithTags("Moderation").WithName("GetGroupAuditLogs").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/me/nickname", async (Guid groupId, UpdateNicknameRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var userId = GetCurrentUserId(principal);
    var member = await db.GroupMembers.Include(item => item.User)
        .FirstOrDefaultAsync(item => item.GroupId == groupId && item.UserId == userId);
    if (member is null) return Results.NotFound(ErrorResponse.From("membership_not_found", "Membership was not found."));
    member.Nickname = request.Nickname?.Trim() ?? string.Empty;
    await db.SaveChangesAsync();
    return Results.Ok(member.ToDto(userId));
})
    .WithTags("Groups")
    .WithName("UpdateOwnGroupNickname")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/me/preferences", async (
    Guid groupId,
    ClaimsPrincipal principal,
    TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var member = await db.GroupMembers.SingleOrDefaultAsync(
        item => item.GroupId == groupId && item.UserId == userId);
    return member is null
        ? Results.NotFound(ErrorResponse.From("membership_not_found", "Membership was not found."))
        : Results.Ok(new GroupMemberPreferencesDto(
            member.Nickname, member.EnableNotifications, member.SharePreciseLocation));
})
    .WithTags("Groups")
    .WithName("GetOwnGroupPreferences")
    .RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/me/preferences", async (
    Guid groupId,
    UpdateGroupMemberPreferencesRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var userId = GetCurrentUserId(principal);
    var member = await db.GroupMembers.SingleOrDefaultAsync(
        item => item.GroupId == groupId && item.UserId == userId);
    if (member is null)
        return Results.NotFound(ErrorResponse.From("membership_not_found", "Membership was not found."));
    member.Nickname = request.Nickname?.Trim() ?? string.Empty;
    member.EnableNotifications = request.EnableNotifications;
    member.SharePreciseLocation = request.SharePreciseLocation;
    await db.SaveChangesAsync();
    return Results.Ok(new GroupMemberPreferencesDto(
        member.Nickname, member.EnableNotifications, member.SharePreciseLocation));
})
    .WithTags("Groups")
    .WithName("UpdateOwnGroupPreferences")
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
    var groupIds = groups.Select(group => group.Id).ToList();
    var memberCounts = await db.GroupMembers
        .Where(member => groupIds.Contains(member.GroupId))
        .GroupBy(member => member.GroupId)
        .ToDictionaryAsync(group => group.Key, group => group.Count());
    return Results.Ok(groups.Select(group => group.ToDto(
        todayCounts.GetValueOrDefault(group.Id),
        memberCounts.GetValueOrDefault(group.Id))).ToList());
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
    var memberCount = await db.GroupMembers.CountAsync(member => member.GroupId == groupId);
    return Results.Ok(group.ToDto(todayCounts.GetValueOrDefault(group.Id), memberCount));
})
    .WithTags("Groups")
    .WithName("GetGroupById")
    .RequireAuthorization();

app.MapPost("/api/groups", async (CreateGroupRequest request, ClaimsPrincipal principal, TapMoodDbContext db, GroupAuthorizationService authorization) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!IsValidGroupCapacity(request.ExpectedMemberCount))
        return Results.BadRequest(ErrorResponse.From(
            "invalid_group_capacity", "Choose a group capacity of 1, 2, 3, 4, or 20."));
    var ownerUserId = GetCurrentUserId(principal);
    var group = new Group
    {
        Id = Guid.NewGuid(),
        Name = request.Name.Trim(),
        Description = request.Description?.Trim(),
        ExpectedMemberCount = request.ExpectedMemberCount,
        AvatarPreset = NormalizeGroupAvatarPreset(request.AvatarPreset),
        CreatedAt = DateTimeOffset.UtcNow,
        OwnerUserId = ownerUserId
    };

    db.Groups.Add(group);
    var roles = await authorization.CreateDefaultRolesAsync(db, group.Id);
    var ownerMember = new GroupMember
    {
        Id = Guid.NewGuid(),
        GroupId = group.Id,
        UserId = ownerUserId,
        StatusText = "Cần check-in",
        Mood = MoodType.Neutral,
        Tags = string.Empty,
        RoleId = roles["Owner"].Id
    };
    db.GroupMembers.Add(ownerMember);
    db.GroupMemberRoles.Add(new GroupMemberRole
    {
        GroupMemberId = ownerMember.Id,
        RoleId = roles["Owner"].Id,
        AssignedAt = DateTimeOffset.UtcNow,
        AssignedByUserId = ownerUserId
    });
    var groupConversation = new Conversation
    {
        Id = Guid.NewGuid(),
        GroupId = group.Id,
        Type = "group",
        CreatedAt = group.CreatedAt
    };
    db.Conversations.Add(groupConversation);
    db.ConversationParticipants.Add(new ConversationParticipant
    {
        ConversationId = groupConversation.Id,
        UserId = ownerUserId,
        JoinedAt = group.CreatedAt
    });
    db.ChatMessages.Add(new ChatMessage
    {
        Id = Guid.NewGuid(),
        GroupId = group.Id,
        ConversationId = groupConversation.Id,
        UserId = ownerUserId,
        Message = "group.created",
        SystemKey = "group.created",
        SystemDataJson = JsonSerializer.Serialize(new { groupName = group.Name }),
        CreatedAt = group.CreatedAt
    });

    await db.SaveChangesAsync();
    return Results.Created($"/api/groups/{group.Id}", group.ToDto(0, 1));
})
    .WithTags("Groups")
    .WithName("CreateGroup")
    .RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}", async (Guid groupId, UpdateGroupRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!IsValidGroupCapacity(request.ExpectedMemberCount))
        return Results.BadRequest(ErrorResponse.From(
            "invalid_group_capacity", "Choose a group capacity of 1, 2, 3, 4, or 20."));

    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (group.OwnerUserId != GetCurrentUserId(principal)) return Results.Forbid();
    if (group.ExpectedMemberCount == 1 && request.ExpectedMemberCount != 1)
        return Results.Conflict(ErrorResponse.From(
            "solo_capacity_locked", "A solo group cannot be converted to a shared group."));
    var memberCount = await db.GroupMembers.CountAsync(member => member.GroupId == groupId);
    if (request.ExpectedMemberCount < memberCount)
        return Results.Conflict(ErrorResponse.From(
            "capacity_below_member_count", "Capacity cannot be lower than the current member count."));

    group.Name = request.Name.Trim();
    group.Description = request.Description?.Trim();
    group.ExpectedMemberCount = request.ExpectedMemberCount;
    group.AvatarPreset = NormalizeGroupAvatarPreset(request.AvatarPreset);
    await db.SaveChangesAsync();

    var todayCounts = await GetTodayCheckInCounts(db);
    return Results.Ok(group.ToDto(todayCounts.GetValueOrDefault(group.Id), memberCount));
})
    .WithTags("Groups")
    .WithName("UpdateGroup")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/avatar", async (
    Guid groupId,
    IFormFile file,
    ClaimsPrincipal principal,
    CloudinaryMediaService cloudinary,
    MediaProcessingService mediaProcessor,
    TapMoodDbContext db,
    CancellationToken cancellationToken) =>
{
    if (!cloudinary.IsConfigured)
        return Results.Problem(
            statusCode: 503,
            title: "Cloudinary is not configured",
            extensions: new Dictionary<string, object?> { ["code"] = "cloudinary_not_configured" });
    var group = await db.Groups.FindAsync([groupId], cancellationToken);
    if (group is null)
        return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (group.OwnerUserId != GetCurrentUserId(principal)) return Results.Forbid();
    try
    {
        await using var optimized = await mediaProcessor.ProcessAsync(
            file, MediaPurpose.Avatar, cancellationToken);
        var previousPublicId = group.AvatarPublicId;
        var upload = await cloudinary.UploadAsync(
            optimized, $"tapmood/groups/{group.Id:N}/avatar", false, cancellationToken);
        group.AvatarUrl = upload.Url;
        group.AvatarPublicId = upload.PublicId;
        if (!string.IsNullOrWhiteSpace(previousPublicId) && previousPublicId != upload.PublicId)
            await cloudinary.DeleteAsync(previousPublicId, "image", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new AvatarUploadDto(group.AvatarUrl));
    }
    catch (MediaProcessingException error)
    {
        return Results.BadRequest(ErrorResponse.From(error.Code, error.Message));
    }
})
    .DisableAntiforgery()
    .WithTags("Groups")
    .WithName("UploadGroupAvatar")
    .RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, GroupAuthorizationService authorization) =>
{
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await authorization.HasPermissionAsync(db, groupId, GetCurrentUserId(principal), GroupPermissions.GroupDelete)) return Results.Forbid();

    db.Groups.Remove(group);
    await db.SaveChangesAsync();
    return Results.NoContent();
})
    .WithTags("Groups")
    .WithName("DeleteGroup")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/home", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, GeminiMoodAssistantService moodAssistant, CloudinaryMediaService cloudinary) =>
{
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var user = await db.Users.FindAsync(currentUserId);
    var settings = await GetGroupSettingsEntity(db, groupId);
    var todayCounts = await GetTodayCheckInCounts(db);
    var members = await db.GroupMembers.Include(member => member.User).Include(member => member.Role)
        .Include(member => member.Roles).ThenInclude(link => link.Role)
        .Where(member => member.GroupId == groupId)
        .OrderByDescending(member => member.UserId == currentUserId)
        .ThenBy(member => member.User!.DisplayName)
        .ToListAsync();
    var unread = await db.Notifications.CountAsync(notification => notification.UserId == currentUserId && !notification.IsRead);

    return Results.Ok(new HomeFeedDto(
        user!.ToDto(),
        group.ToDto(todayCounts.GetValueOrDefault(group.Id), members.Count),
        BuildCheckInStatus(groupId, settings),
        members.Select(member => member.ToDto(currentUserId)).ToList(),
        await BuildVlogMap(db, groupId, cloudinary),
        await BuildMoodSync(db, groupId, settings, moodAssistant, false, false),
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

    var members = await db.GroupMembers.Include(member => member.User).Include(member => member.Role)
        .Include(member => member.Roles).ThenInclude(link => link.Role)
        .Where(member => member.GroupId == groupId)
        .OrderByDescending(member => member.UserId == currentUserId)
        .ThenBy(member => member.User!.DisplayName)
        .ToListAsync();

    return Results.Ok(members.Select(member => member.ToDto(currentUserId)).ToList());
})
    .WithTags("Members")
    .WithName("GetGroupMembers")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/presence", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();
    var members = await db.GroupMembers
        .Where(member => member.GroupId == groupId)
        .Select(member => new MemberPresenceDto(
            member.UserId,
            member.User != null && member.User.ActivityStatus != "invisible" && !member.User.HideActiveStatus && member.User.LastActiveAt.HasValue && DateTimeOffset.UtcNow - member.User.LastActiveAt.Value < TimeSpan.FromMinutes(2),
            member.User != null && member.User.ActivityStatus != "invisible" && !member.User.HideActiveStatus
                ? member.User.LastActiveAt
                : null,
            member.User == null ? "online" : member.User.ActivityStatus,
            member.User != null && member.User.ActivityStatus != "invisible" && !member.User.HideActiveStatus))
        .ToListAsync();
    return Results.Ok(members);
}).WithTags("Members").WithName("GetGroupPresence").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/me/access", async (
    Guid groupId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound();
    var member = await db.GroupMembers
        .Where(item => item.GroupId == groupId && item.UserId == userId)
        .Select(item => new { item.Id, item.RoleId })
        .SingleAsync();
    var systemRoles = await db.GroupRoles
        .Where(role => role.GroupId == groupId && role.IsSystem &&
            (db.GroupMemberRoles.Any(link =>
                link.GroupMemberId == member.Id && link.RoleId == role.Id) ||
             member.RoleId == role.Id))
        .OrderBy(role => role.Position)
        .Select(role => role.Name)
        .ToArrayAsync();
    return Results.Ok(new GroupAccessDto(
        await authorization.GetPermissionsAsync(db, groupId, userId),
        systemRoles,
        group.OwnerUserId == userId));
}).WithTags("Members").WithName("GetOwnGroupAccess").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/leave", async (
    Guid groupId,
    LeaveGroupRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    AuditService audit) =>
{
    var userId = GetCurrentUserId(principal);
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(
        ErrorResponse.From("group_not_found", "Group was not found."));
    var member = await db.GroupMembers.Include(item => item.User)
        .SingleOrDefaultAsync(item => item.GroupId == groupId && item.UserId == userId);
    if (member is null) return Results.NotFound(
        ErrorResponse.From("membership_not_found", "Membership was not found."));

    var heldSystemRoles = await db.GroupRoles
        .Where(role => role.GroupId == groupId && role.IsSystem &&
            (db.GroupMemberRoles.Any(link =>
                link.GroupMemberId == member.Id && link.RoleId == role.Id) ||
             member.RoleId == role.Id))
        .ToListAsync();

    if (group.OwnerUserId == userId)
    {
        if (!request.SuccessorOwnerUserId.HasValue)
            return Results.Conflict(ErrorResponse.From(
                "owner_successor_required",
                "Transfer ownership to another member before leaving."));
        var successor = await db.GroupMembers.SingleOrDefaultAsync(item =>
            item.GroupId == groupId &&
            item.UserId == request.SuccessorOwnerUserId.Value &&
            item.UserId != userId);
        if (successor is null)
            return Results.BadRequest(ErrorResponse.From(
                "invalid_owner_successor", "Choose another member of this group."));
        var ownerRole = await db.GroupRoles.SingleAsync(role =>
            role.GroupId == groupId && role.IsLeader);
        if (!await db.GroupMemberRoles.AnyAsync(link =>
                link.GroupMemberId == successor.Id && link.RoleId == ownerRole.Id))
            db.GroupMemberRoles.Add(new GroupMemberRole
            {
                GroupMemberId = successor.Id,
                RoleId = ownerRole.Id,
                AssignedAt = DateTimeOffset.UtcNow,
                AssignedByUserId = userId
            });
        successor.RoleId = ownerRole.Id;
        group.OwnerUserId = successor.UserId;
        audit.Record(db, userId, "group.owner_transferred", "user",
            successor.UserId, groupId);
    }
    else
    {
        foreach (var role in heldSystemRoles.Where(role =>
                     role.Name is "Admin" or "Moderator"))
        {
            var anotherHolderExists = await db.GroupMembers.AnyAsync(other =>
                other.GroupId == groupId &&
                other.Id != member.Id &&
                (other.RoleId == role.Id ||
                 db.GroupMemberRoles.Any(link =>
                     link.GroupMemberId == other.Id && link.RoleId == role.Id)));
            if (!anotherHolderExists)
                return Results.Conflict(ErrorResponse.From(
                    "role_successor_required",
                    $"Assign the {role.Name} role to another member before leaving."));
        }
    }

    var groupConversation = await db.Conversations.SingleOrDefaultAsync(item =>
        item.GroupId == groupId && item.Type == "group");
    if (groupConversation is not null)
    {
        db.ChatMessages.Add(new ChatMessage
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            ConversationId = groupConversation.Id,
            UserId = userId,
            Message = "member.left",
            SystemKey = "member.left",
            SystemDataJson = JsonSerializer.Serialize(new
            {
                userId,
                displayName = member.User?.DisplayName ?? member.Nickname
            }),
            CreatedAt = DateTimeOffset.UtcNow
        });
        var participant = await db.ConversationParticipants.FindAsync(
            groupConversation.Id, userId);
        if (participant is not null) db.ConversationParticipants.Remove(participant);
    }
    db.GroupMembers.Remove(member);
    audit.Record(db, userId, "member.left", "user", userId, groupId);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Members").WithName("LeaveGroup").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/roles", async (
    Guid groupId,
    ClaimsPrincipal principal,
    TapMoodDbContext db) =>
{
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    var roles = await db.GroupRoles
        .Where(role => role.GroupId == groupId)
        .OrderBy(role => role.Position)
        .ThenBy(role => role.Name)
        .ToListAsync();
    var permissions = await db.RolePermissions
        .Where(item => roles.Select(role => role.Id).Contains(item.RoleId))
        .ToListAsync();
    return Results.Ok(roles.Select(role => ToRoleDto(role, permissions)).ToList());
}).WithTags("Roles").WithName("GetGroupRoles").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/roles", async (
    Guid groupId,
    CreateGroupRoleRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!await authorization.HasPermissionAsync(
            db, groupId, GetCurrentUserId(principal), GroupPermissions.RolesManage))
        return Results.Forbid();
    string[] permissions;
    try { permissions = GroupAuthorizationService.NormalizePermissions(request.Permissions); }
    catch (ArgumentException error) { return Results.BadRequest(ErrorResponse.From("invalid_permission", error.Message)); }
    var actorId = GetCurrentUserId(principal);
    var actorPermissions = await authorization.GetPermissionsAsync(db, groupId, actorId);
    if (permissions.Except(actorPermissions, StringComparer.OrdinalIgnoreCase).Any())
        return Results.Forbid();
    var name = request.Name.Trim();
    if (await db.GroupRoles.AnyAsync(role => role.GroupId == groupId && role.Name.ToLower() == name.ToLower()))
        return Results.Conflict(ErrorResponse.From("role_name_exists", "A role with this name already exists."));
    var role = new GroupRole
    {
        Id = Guid.NewGuid(), GroupId = groupId, Name = name, Color = request.Color.ToUpperInvariant(),
        Position = (await db.GroupRoles.Where(item => item.GroupId == groupId).MaxAsync(item => (int?)item.Position) ?? 0) + 1,
        IconEmoji = string.IsNullOrWhiteSpace(request.IconEmoji) ? null : request.IconEmoji.Trim()
    };
    db.GroupRoles.Add(role);
    GroupAuthorizationService.ReplacePermissions(db, role, permissions);
    audit.Record(db, GetCurrentUserId(principal), "role.created", "role", role.Id, groupId,
        new { role.Name, role.Color, permissions });
    await db.SaveChangesAsync();
    return Results.Created($"/api/groups/{groupId}/roles/{role.Id}", ToRoleDto(role,
        await db.RolePermissions.Where(item => item.RoleId == role.Id).ToListAsync()));
}).WithTags("Roles").WithName("CreateGroupRole").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/roles/{roleId:guid}", async (
    Guid groupId,
    Guid roleId,
    UpdateGroupRoleRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    if (!await authorization.HasPermissionAsync(
            db, groupId, GetCurrentUserId(principal), GroupPermissions.RolesManage))
        return Results.Forbid();
    var role = await db.GroupRoles.SingleOrDefaultAsync(item => item.Id == roleId && item.GroupId == groupId);
    if (role is null) return Results.NotFound();
    if (role.IsSystem) return Results.Conflict(ErrorResponse.From("system_role_immutable", "Default roles cannot be edited."));
    string[] permissions;
    try { permissions = GroupAuthorizationService.NormalizePermissions(request.Permissions); }
    catch (ArgumentException error) { return Results.BadRequest(ErrorResponse.From("invalid_permission", error.Message)); }
    var actorId = GetCurrentUserId(principal);
    var actorPermissions = await authorization.GetPermissionsAsync(db, groupId, actorId);
    if (permissions.Except(actorPermissions, StringComparer.OrdinalIgnoreCase).Any())
        return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group?.OwnerUserId != actorId)
    {
        var actorMemberId = await db.GroupMembers
            .Where(item => item.GroupId == groupId && item.UserId == actorId)
            .Select(item => item.Id).SingleAsync();
        var actorTopPosition = await db.GroupRoles
            .Where(item => db.GroupMemberRoles.Any(link =>
                link.GroupMemberId == actorMemberId && link.RoleId == item.Id))
            .MinAsync(item => (int?)item.Position);
        if (!actorTopPosition.HasValue ||
            role.Position <= actorTopPosition.Value ||
            request.Position <= actorTopPosition.Value)
            return Results.Forbid();
    }
    role.Name = request.Name.Trim();
    role.Color = request.Color.ToUpperInvariant();
    role.Position = Math.Max(3, request.Position);
    role.IconEmoji = string.IsNullOrWhiteSpace(request.IconEmoji) ? null : request.IconEmoji.Trim();
    if (role.IconEmoji is not null)
    {
        role.IconUrl = null;
        role.IconPublicId = null;
    }
    GroupAuthorizationService.ReplacePermissions(db, role, permissions);
    audit.Record(db, GetCurrentUserId(principal), "role.updated", "role", role.Id, groupId,
        new { role.Name, role.Color, permissions, role.Position });
    await db.SaveChangesAsync();
    return Results.Ok(ToRoleDto(role,
        await db.RolePermissions.Where(item => item.RoleId == role.Id).ToListAsync()));
}).WithTags("Roles").WithName("UpdateGroupRole").RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/roles/{roleId:guid}", async (
    Guid groupId,
    Guid roleId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    if (!await authorization.HasPermissionAsync(
            db, groupId, GetCurrentUserId(principal), GroupPermissions.RolesManage))
        return Results.Forbid();
    var role = await db.GroupRoles.SingleOrDefaultAsync(item => item.Id == roleId && item.GroupId == groupId);
    if (role is null) return Results.NotFound();
    if (role.IsSystem) return Results.Conflict(ErrorResponse.From("system_role_immutable", "Default roles cannot be deleted."));
    if (!await CanManageRoleAsync(
            db, groupId, GetCurrentUserId(principal), role.Position))
        return Results.Forbid();
    if (await db.GroupMembers.AnyAsync(item => item.RoleId == roleId))
        return Results.Conflict(ErrorResponse.From("role_in_use", "Move members to another role before deleting it."));
    db.GroupRoles.Remove(role);
    audit.Record(db, GetCurrentUserId(principal), "role.deleted", "role", role.Id, groupId,
        new { role.Name });
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Roles").WithName("DeleteGroupRole").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/roles/{roleId:guid}/icon", async (
    Guid groupId,
    Guid roleId,
    IFormFile file,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    MediaProcessingService mediaProcessor,
    CloudinaryMediaService cloudinary,
    CancellationToken cancellationToken) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(
            db, groupId, actorId, GroupPermissions.RolesManage, cancellationToken))
        return Results.Forbid();
    var role = await db.GroupRoles.SingleOrDefaultAsync(
        item => item.Id == roleId && item.GroupId == groupId, cancellationToken);
    if (role is null) return Results.NotFound();
    if (role.IsSystem)
        return Results.Conflict(ErrorResponse.From(
            "system_role_immutable", "Default roles cannot be edited."));
    if (!await CanManageRoleAsync(db, groupId, actorId, role.Position))
        return Results.Forbid();
    if (file.Length > 256 * 1024 ||
        file.ContentType is not ("image/png" or "image/webp"))
        return Results.BadRequest(ErrorResponse.From(
            "role_icon_invalid", "Use a transparent PNG or WebP up to 256 KB."));
    if (!await HasTransparentAlphaAsync(file, cancellationToken))
        return Results.BadRequest(ErrorResponse.From(
            "role_icon_alpha_required", "The role icon must have a transparent background."));

    try
    {
        await using var optimized = await mediaProcessor.ProcessAsync(
            file, MediaPurpose.RoleIcon, cancellationToken);
        var upload = await cloudinary.UploadAsync(
            optimized, $"tapmood/groups/{groupId:N}/roles/{roleId:N}", false,
            cancellationToken);
        role.IconUrl = upload.Url;
        role.IconPublicId = upload.PublicId;
        role.IconEmoji = null;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(ToRoleDto(role,
            await db.RolePermissions.Where(item => item.RoleId == role.Id)
                .ToListAsync(cancellationToken)));
    }
    catch (MediaProcessingException error)
    {
        return Results.BadRequest(ErrorResponse.From(error.Code, error.Message));
    }
}).WithTags("Roles").WithName("UploadRoleIcon").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/members/{memberUserId:guid}/role", async (
    Guid groupId,
    Guid memberUserId,
    AssignMemberRoleRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(
            db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound();
    if (group.OwnerUserId == memberUserId)
        return Results.Conflict(ErrorResponse.From("owner_role_immutable", "The owner role cannot be reassigned."));
    var role = await db.GroupRoles.SingleOrDefaultAsync(
        item => item.Id == request.RoleId && item.GroupId == groupId);
    if (role is null) return Results.BadRequest(ErrorResponse.From("role_not_found", "Role was not found in this group."));
    if (role.IsLeader) return Results.BadRequest(ErrorResponse.From("owner_role_reserved", "The owner role is reserved."));
    var member = await db.GroupMembers.Include(item => item.User).Include(item => item.Role)
        .Include(item => item.Roles).ThenInclude(link => link.Role)
        .SingleOrDefaultAsync(item => item.GroupId == groupId && item.UserId == memberUserId);
    if (member is null) return Results.NotFound();
    var actorRole = await db.GroupMembers.Where(item => item.GroupId == groupId && item.UserId == actorId)
        .Select(item => item.Role).SingleOrDefaultAsync();
    if (group.OwnerUserId != actorId &&
        (actorRole is null || member.Role is null ||
         member.Role.Position <= actorRole.Position || role.Position < actorRole.Position))
        return Results.Forbid();
    db.GroupMemberRoles.RemoveRange(member.Roles);
    db.GroupMemberRoles.Add(new GroupMemberRole
    {
        GroupMemberId = member.Id,
        RoleId = role.Id,
        AssignedAt = DateTimeOffset.UtcNow,
        AssignedByUserId = actorId
    });
    member.RoleId = role.Id;
    audit.Record(db, actorId, "member.role_assigned", "user",
        memberUserId, groupId, new { roleId = role.Id, role.Name });
    await db.SaveChangesAsync();
    return Results.Ok(member.ToDto(actorId));
}).WithTags("Roles").WithName("AssignMemberRole").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/members/{memberUserId:guid}/roles", async (
    Guid groupId,
    Guid memberUserId,
    AssignMemberRolesRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(
            db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound();
    if (group.OwnerUserId == memberUserId)
        return Results.Conflict(ErrorResponse.From(
            "owner_role_immutable", "The owner role cannot be reassigned."));
    var requestedIds = request.RoleIds.Distinct().ToArray();
    if (requestedIds.Length == 0)
        return Results.BadRequest(ErrorResponse.From(
            "role_required", "Assign at least one role."));
    var requestedRoles = await db.GroupRoles
        .Where(item => item.GroupId == groupId && requestedIds.Contains(item.Id))
        .OrderBy(item => item.Position).ToListAsync();
    if (requestedRoles.Count != requestedIds.Length || requestedRoles.Any(item => item.IsLeader))
        return Results.BadRequest(ErrorResponse.From(
            "invalid_roles", "One or more roles cannot be assigned."));
    var member = await db.GroupMembers
        .Include(item => item.User)
        .Include(item => item.Roles).ThenInclude(item => item.Role)
        .SingleOrDefaultAsync(item => item.GroupId == groupId && item.UserId == memberUserId);
    if (member is null) return Results.NotFound();

    if (group.OwnerUserId != actorId)
    {
        var actorMemberId = await db.GroupMembers
            .Where(item => item.GroupId == groupId && item.UserId == actorId)
            .Select(item => item.Id).SingleAsync();
        var actorTop = await db.GroupRoles
            .Where(role => role.GroupId == groupId &&
                db.GroupMemberRoles.Any(link =>
                    link.GroupMemberId == actorMemberId && link.RoleId == role.Id))
            .MinAsync(role => (int?)role.Position);
        var targetTop = member.Roles
            .Where(item => item.Role is not null)
            .Select(item => (int?)item.Role!.Position).Min();
        if (!actorTop.HasValue ||
            (targetTop.HasValue && targetTop.Value <= actorTop.Value) ||
            requestedRoles.Any(role => role.Position <= actorTop.Value))
            return Results.Forbid();
    }

    db.GroupMemberRoles.RemoveRange(member.Roles);
    foreach (var role in requestedRoles)
        db.GroupMemberRoles.Add(new GroupMemberRole
        {
            GroupMemberId = member.Id,
            RoleId = role.Id,
            AssignedAt = DateTimeOffset.UtcNow,
            AssignedByUserId = actorId
        });
    member.RoleId = requestedRoles[0].Id;
    audit.Record(db, actorId, "member.roles_assigned", "user", memberUserId,
        groupId, new { roleIds = requestedIds });
    await db.SaveChangesAsync();
    return Results.Ok(member.ToDto(actorId));
}).WithTags("Roles").WithName("AssignMemberRoles").RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/members/{memberUserId:guid}", async (
    Guid groupId,
    Guid memberUserId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound();
    if (group.OwnerUserId == memberUserId)
        return Results.Conflict(ErrorResponse.From("owner_protected", "The group owner cannot be removed."));
    var member = await db.GroupMembers.SingleOrDefaultAsync(
        item => item.GroupId == groupId && item.UserId == memberUserId);
    if (member is null) return Results.NotFound();
    db.GroupMembers.Remove(member);
    audit.Record(db, actorId, "member.kicked", "user", memberUserId, groupId);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Moderation").WithName("KickGroupMember").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/bans/{memberUserId:guid}", async (
    Guid groupId,
    Guid memberUserId,
    ModerateMemberRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound();
    if (group.OwnerUserId == memberUserId)
        return Results.Conflict(ErrorResponse.From("owner_protected", "The group owner cannot be banned."));
    var existing = await db.GroupBans.FirstOrDefaultAsync(
        item => item.GroupId == groupId && item.UserId == memberUserId && item.RevokedAt == null);
    if (existing is not null) return Results.Conflict(ErrorResponse.From("already_banned", "User is already banned."));
    var ban = new GroupBan
    {
        Id = Guid.NewGuid(), GroupId = groupId, UserId = memberUserId,
        BannedByUserId = actorId, Reason = request.Reason?.Trim(),
        CreatedAt = DateTimeOffset.UtcNow
    };
    db.GroupBans.Add(ban);
    var membership = await db.GroupMembers.SingleOrDefaultAsync(
        item => item.GroupId == groupId && item.UserId == memberUserId);
    if (membership is not null) db.GroupMembers.Remove(membership);
    audit.Record(db, actorId, "member.banned", "user", memberUserId, groupId,
        new { reason = ban.Reason });
    await db.SaveChangesAsync();
    return Results.Ok(ban);
}).WithTags("Moderation").WithName("BanGroupMember").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/bans", async (
    Guid groupId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization) =>
{
    if (!await authorization.HasPermissionAsync(
            db, groupId, GetCurrentUserId(principal), GroupPermissions.MembersManage))
        return Results.Forbid();
    var bans = await db.GroupBans
        .Where(item => item.GroupId == groupId && item.RevokedAt == null)
        .Join(db.Users, ban => ban.UserId, user => user.Id,
            (ban, user) => new GroupBanDto(
                ban.Id, ban.UserId, user.DisplayName, ban.Reason, ban.CreatedAt))
        .OrderByDescending(item => item.CreatedAt)
        .ToListAsync();
    return Results.Ok(bans);
}).WithTags("Moderation").WithName("GetGroupBans").RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/bans/{memberUserId:guid}", async (
    Guid groupId,
    Guid memberUserId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    GroupAuthorizationService authorization,
    AuditService audit) =>
{
    var actorId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(db, groupId, actorId, GroupPermissions.MembersManage))
        return Results.Forbid();
    var ban = await db.GroupBans.FirstOrDefaultAsync(
        item => item.GroupId == groupId && item.UserId == memberUserId && item.RevokedAt == null);
    if (ban is null) return Results.NotFound();
    ban.RevokedAt = DateTimeOffset.UtcNow;
    audit.Record(db, actorId, "member.unbanned", "user", memberUserId, groupId);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Moderation").WithName("UnbanGroupMember").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/invites", async (Guid groupId, CreateInviteRequest request, ClaimsPrincipal principal, HttpContext http, TapMoodDbContext db, GroupAuthorizationService authorization) =>
{
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await authorization.HasPermissionAsync(db, groupId, currentUserId, GroupPermissions.InviteCreate)) return Results.Forbid();
    var memberCount = await db.GroupMembers.CountAsync(member => member.GroupId == groupId);
    if (memberCount >= group.ExpectedMemberCount)
        return Results.Conflict(ErrorResponse.From("group_full", "This group has reached its member limit."));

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
    var invitedUser = await db.Users.FirstOrDefaultAsync(user =>
        user.Email == invite.EmailOrPhone || user.PhoneNumber == invite.EmailOrPhone);
    if (invitedUser is not null)
        AddNotification(db, invitedUser.Id, "invite", "Bạn có lời mời mới", "Một nhóm đang chờ bạn vào quẩy cùng ✨");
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
    var isRelational = db.Database.IsRelational();
    await using var transaction = isRelational
        ? await db.Database.BeginTransactionAsync()
        : null;
    var invite = await db.GroupInvites.Include(item => item.Group)
        .FirstOrDefaultAsync(item => item.Token == token);
    if (invite is null) return Results.NotFound(ErrorResponse.From("invite_not_found", "Invite was not found."));
    if (invite.ExpiresAt <= DateTimeOffset.UtcNow) return Results.BadRequest(ErrorResponse.From("invite_expired", "Invite has expired."));

    var currentUserId = GetCurrentUserId(principal);
    if (await db.GroupBans.AnyAsync(item =>
            item.GroupId == invite.GroupId &&
            item.UserId == currentUserId &&
            item.RevokedAt == null))
        return Results.Forbid();
    var lockedGroup = isRelational
        ? await db.Groups
            .FromSqlInterpolated($"SELECT * FROM \"Groups\" WHERE \"Id\" = {invite.GroupId} FOR UPDATE")
            .SingleAsync()
        : await db.Groups.SingleAsync(group => group.Id == invite.GroupId);
    var alreadyMember = await db.GroupMembers.AnyAsync(member => member.GroupId == invite.GroupId && member.UserId == currentUserId);
    if (!alreadyMember)
    {
        var memberCount = await db.GroupMembers.CountAsync(member => member.GroupId == invite.GroupId);
        if (memberCount >= lockedGroup.ExpectedMemberCount)
            return Results.Conflict(ErrorResponse.From("group_full", "This group has reached its member limit."));
        var memberRoleId = await db.GroupRoles
            .Where(role => role.GroupId == invite.GroupId && role.Name == "Member")
            .Select(role => (Guid?)role.Id)
            .FirstOrDefaultAsync();
        var joinedMember = new GroupMember
        {
            Id = Guid.NewGuid(),
            GroupId = invite.GroupId,
            UserId = currentUserId,
            StatusText = "Chưa check-in",
            Mood = MoodType.Neutral,
            Nickname = "",
            Tags = "invited",
            RoleId = memberRoleId
        };
        db.GroupMembers.Add(joinedMember);
        if (memberRoleId.HasValue)
            db.GroupMemberRoles.Add(new GroupMemberRole
            {
                GroupMemberId = joinedMember.Id,
                RoleId = memberRoleId.Value,
                AssignedAt = DateTimeOffset.UtcNow,
                AssignedByUserId = invite.CreatedByUserId
            });

        var groupConversation = await db.Conversations.SingleOrDefaultAsync(
            item => item.GroupId == invite.GroupId && item.Type == "group");
        if (groupConversation is null)
        {
            groupConversation = new Conversation
            {
                Id = Guid.NewGuid(),
                GroupId = invite.GroupId,
                Type = "group",
                CreatedAt = lockedGroup.CreatedAt
            };
            db.Conversations.Add(groupConversation);
        }
        db.ConversationParticipants.Add(new ConversationParticipant
        {
            ConversationId = groupConversation.Id,
            UserId = currentUserId,
            JoinedAt = DateTimeOffset.UtcNow
        });
        var joinedDisplayName = await db.Users.Where(item => item.Id == currentUserId)
            .Select(item => item.DisplayName).SingleAsync();
        db.ChatMessages.Add(new ChatMessage
        {
            Id = Guid.NewGuid(),
            GroupId = invite.GroupId,
            ConversationId = groupConversation.Id,
            UserId = currentUserId,
            Message = "member.joined",
            SystemKey = "member.joined",
            SystemDataJson = JsonSerializer.Serialize(new
            {
                userId = currentUserId,
                displayName = joinedDisplayName
            }),
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    invite.AcceptedAt = DateTimeOffset.UtcNow;
    invite.AcceptedByUserId = currentUserId;
    await db.SaveChangesAsync();
    if (transaction is not null)
        await transaction.CommitAsync();

    var todayCounts = await GetTodayCheckInCounts(db);
    var acceptedMemberCount = await db.GroupMembers.CountAsync(member => member.GroupId == invite.GroupId);
    return Results.Ok(new AcceptInviteDto(
        invite.Group!.ToDto(todayCounts.GetValueOrDefault(invite.GroupId), acceptedMemberCount),
        alreadyMember));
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

app.MapGet("/api/groups/{groupId:guid}/checkins", async (Guid groupId, int? limit, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    var query = db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId)
        .OrderByDescending(checkIn => checkIn.CreatedAt);

    var checkIns = limit is > 0 ? await query.Take(limit.Value).ToListAsync() : await query.ToListAsync();
    var dtos = checkIns.Select(checkIn =>
        checkIn.ToDto() with { VideoUrl = cloudinary.CreateDeliveryUrl(checkIn.VideoUrl, checkIn.CloudinaryPublicId, checkIn.CloudinaryResourceType) });
    return Results.Ok(dtos);
})
    .WithTags("Check-ins")
    .WithName("GetCheckIns")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/checkins/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();

    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .OrderByDescending(checkIn => checkIn.CreatedAt)
        .ToListAsync();

    var dtos = checkIns.Select(checkIn =>
        checkIn.ToDto() with { VideoUrl = cloudinary.CreateDeliveryUrl(checkIn.VideoUrl, checkIn.CloudinaryPublicId, checkIn.CloudinaryResourceType) });
    return Results.Ok(dtos);
})
    .WithTags("Check-ins")
    .WithName("GetTodayCheckIns")
    .RequireAuthorization();

app.MapPost("/api/checkins/video-upload", async (IFormFile file, long? trimStartMs, ClaimsPrincipal principal, TapMoodDbContext db, MediaProcessingService mediaProcessor, CloudinaryMediaService cloudinary, CancellationToken cancellationToken) =>
{
    if (!cloudinary.IsConfigured)
        return Results.Problem(statusCode: 503, title: "Cloudinary is not configured");
    try
    {
        var userId = GetCurrentUserId(principal);
        await using var optimized = await mediaProcessor.ProcessAsync(
            file,
            MediaPurpose.CheckInVideo,
            cancellationToken,
            trimStartMs);
        var upload = await cloudinary.UploadAsync(
            optimized,
            $"tapmood/pending/checkins/{userId:N}/{Guid.NewGuid():N}",
            true,
            cancellationToken);
        db.PendingMediaUploads.Add(new PendingMediaUpload
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            PublicId = upload.PublicId,
            ResourceType = upload.ResourceType,
            Url = upload.Url,
            SizeBytes = upload.SizeBytes,
            Width = upload.Width,
            Height = upload.Height,
            DurationMs = upload.DurationMs,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new CheckInVideoUploadDto(
            upload.PublicId, upload.Url, upload.SizeBytes, upload.Width, upload.Height, upload.DurationMs));
    }
    catch (MediaProcessingException error)
    {
        return Results.BadRequest(ErrorResponse.From(error.Code, error.Message));
    }
})
    .DisableAntiforgery()
    .WithTags("Check-ins")
    .WithName("CreateCheckInVideoUpload")
    .RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/checkins", async (Guid groupId, CreateCheckInRequest request, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime, CloudinaryMediaService cloudinary) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;
    if (request.Latitude.HasValue != request.Longitude.HasValue)
        return Results.BadRequest(ErrorResponse.From("invalid_location", "Latitude and longitude must both be provided or both omitted."));

    var pending = await db.PendingMediaUploads.FirstOrDefaultAsync(item =>
        item.PublicId == request.VideoUrl.Trim() && item.UserId == currentUserId && item.CommittedAt == null);
    if (pending is null)
        return Results.BadRequest(ErrorResponse.From("video_upload_invalid", "The uploaded check-in video is missing or invalid."));
    pending.CommittedAt = DateTimeOffset.UtcNow;
    var groupSettings = await GetGroupSettingsEntity(db, groupId);
    var userTimeZone = await db.Users.Where(item => item.Id == currentUserId)
        .Select(item => item.TimeZone).FirstOrDefaultAsync() ?? "UTC";
    var slotTime = NearestCheckInSlot(
        DateTimeOffset.UtcNow,
        userTimeZone,
        ParseCheckInSlots(groupSettings.CheckInSlotTimes));
    var localDate = LocalDate(DateTimeOffset.UtcNow, userTimeZone);
    var existingInSlot = await db.CheckIns.AnyAsync(item =>
        item.GroupId == groupId && item.UserId == currentUserId &&
        item.SlotTime == slotTime && item.DeletedAt == null &&
        item.CreatedAt >= localDate.StartUtc && item.CreatedAt < localDate.EndUtc);
    if (existingInSlot)
        return Results.Conflict(ErrorResponse.From("checkin_slot_already_used",
            "You already checked in for this time slot."));

    var checkIn = new CheckIn
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        UserId = currentUserId,
        Mood = request.Mood,
        PlaceName = request.PlaceName?.Trim(),
        Latitude = request.Latitude,
        Longitude = request.Longitude,
        VideoUrl = pending.Url,
        CloudinaryPublicId = pending.PublicId,
        CloudinaryResourceType = pending.ResourceType,
        MediaStatus = "ready",
        MediaWidth = pending.Width,
        MediaHeight = pending.Height,
        MediaDurationMs = pending.DurationMs,
        MediaBytes = pending.SizeBytes,
        CreatedAt = DateTimeOffset.UtcNow,
        Note = request.Note.Trim(),
        SlotTime = slotTime,
        SlotTimeZone = userTimeZone
    };

    db.CheckIns.Add(checkIn);
    var checkInRecipients = await db.GroupMembers
        .Where(item => item.GroupId == groupId && item.UserId != currentUserId)
        .Select(item => item.UserId).ToListAsync();
    foreach (var recipientId in checkInRecipients)
        AddNotification(db, recipientId, "member_check_in", "Có người vừa check-in",
            $"{(await db.Users.FindAsync(currentUserId))?.DisplayName ?? "Một thành viên"} vừa cập nhật mood.");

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
    var dto = checkIn.ToDto() with { VideoUrl = cloudinary.CreateDeliveryUrl(checkIn.VideoUrl, checkIn.CloudinaryPublicId, checkIn.CloudinaryResourceType) };
    await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("story.changed", dto);
    return Results.Created($"/api/groups/{groupId}/checkins/{checkIn.Id}", dto);
})
    .WithTags("Check-ins")
    .WithName("CreateCheckIn")
    .RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/checkins/{checkInId:guid}", async (Guid groupId, Guid checkInId, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary, CancellationToken cancellationToken) =>
{
    var checkIn = await db.CheckIns.FirstOrDefaultAsync(item => item.Id == checkInId && item.GroupId == groupId);
    if (checkIn is null) return Results.NotFound(ErrorResponse.From("checkin_not_found", "Check-in was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (checkIn.UserId != currentUserId && !await IsGroupLeader(db, groupId, currentUserId)) return Results.Forbid();

    checkIn.DeletedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    return Results.NoContent();
})
    .WithTags("Check-ins")
    .WithName("DeleteCheckIn")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/feed/checkins/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary) =>
{
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();
    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns.Include(item => item.User)
        .Where(item => item.GroupId == groupId && item.DeletedAt == null &&
                       item.CreatedAt >= today && item.CreatedAt < tomorrow)
        .OrderByDescending(item => item.CreatedAt).ToListAsync();
    var posts = await BuildCheckInPosts(db, groupId, checkIns, currentUserId, cloudinary);
    var shares = await db.CheckInShares.Include(item => item.CheckIn)!.ThenInclude(item => item!.User)
        .Include(item => item.SharedByUser)
        .Where(item => item.GroupId == groupId && item.DeletedAt == null &&
                       item.CreatedAt >= today && item.CreatedAt < tomorrow)
        .OrderByDescending(item => item.CreatedAt).ToListAsync();
    var shareIds = shares.Select(item => item.Id).ToArray();
    var shareReactions = await db.CheckInShareReactions
        .Where(item => shareIds.Contains(item.ShareId)).ToListAsync();
    foreach (var share in shares.Where(item => item.CheckIn is not null))
    {
        var original = posts.FirstOrDefault(item => item.Id == share.CheckInId);
        if (original is null) continue;
        posts.Add(original with
        {
            Reactions = shareReactions.Where(item => item.ShareId == share.Id)
                .GroupBy(item => item.Emoji)
                .Select(group => new CheckInReactionDto(group.Key, group.Count(),
                    group.Any(item => item.UserId == currentUserId))).ToList(),
            CommentCount = 0,
            LatestComments = [],
            ShareId = share.Id,
            SharedByUserId = share.SharedByUserId,
            SharedByName = share.SharedByUser?.DisplayName ?? string.Empty,
            SharedByAvatarUrl = share.SharedByUser?.AvatarUrl,
            SharedAt = share.CreatedAt,
            SharedByMe = share.SharedByUserId == currentUserId
        });
    }
    return Results.Ok(posts.OrderByDescending(item => item.SharedAt ?? item.CreatedAt));
}).WithTags("Feed").WithName("GetTodayCheckInFeed").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/checkins/{checkInId:guid}/share", async (
    Guid groupId, Guid checkInId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    var checkIn = await db.CheckIns.FirstOrDefaultAsync(item =>
        item.Id == checkInId && item.GroupId == groupId && item.DeletedAt == null);
    if (checkIn is null) return Results.NotFound();
    if (checkIn.UserId == userId)
        return Results.BadRequest(ErrorResponse.From("cannot_share_own_checkin",
            "You cannot share your own check-in."));
    var share = await db.CheckInShares.FirstOrDefaultAsync(item =>
        item.CheckInId == checkInId && item.SharedByUserId == userId);
    if (share is null)
    {
        share = new CheckInShare { Id = Guid.NewGuid(), GroupId = groupId,
            CheckInId = checkInId, SharedByUserId = userId, CreatedAt = DateTimeOffset.UtcNow };
        db.CheckInShares.Add(share);
    }
    else
    {
        share.DeletedAt = null;
        share.CreatedAt = DateTimeOffset.UtcNow;
    }
    await db.SaveChangesAsync();
    return Results.Ok(new { share.Id, share.CreatedAt });
}).WithTags("Feed").WithName("ShareCheckIn").RequireAuthorization();

app.MapDelete("/api/groups/{groupId:guid}/checkins/{checkInId:guid}/share", async (
    Guid groupId, Guid checkInId, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var share = await db.CheckInShares.FirstOrDefaultAsync(item =>
        item.GroupId == groupId && item.CheckInId == checkInId &&
        item.SharedByUserId == userId && item.DeletedAt == null);
    if (share is null) return Results.NotFound();
    share.DeletedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Feed").WithName("UnshareCheckIn").RequireAuthorization();

app.MapPut("/api/groups/{groupId:guid}/shares/{shareId:guid}/reaction", async (
    Guid groupId, Guid shareId, ReactToCheckInRequest request,
    ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!await db.CheckInShares.AnyAsync(item => item.Id == shareId &&
            item.GroupId == groupId && item.DeletedAt == null)) return Results.NotFound();
    var reaction = await db.CheckInShareReactions.FirstOrDefaultAsync(item =>
        item.ShareId == shareId && item.UserId == userId);
    if (reaction is null) db.CheckInShareReactions.Add(new CheckInShareReaction
        { Id = Guid.NewGuid(), ShareId = shareId, UserId = userId, Emoji = request.Emoji });
    else if (reaction.Emoji == request.Emoji) db.CheckInShareReactions.Remove(reaction);
    else reaction.Emoji = request.Emoji;
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Feed").WithName("ReactToSharedCheckIn").RequireAuthorization();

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
    return Results.Ok(new MemberProfileDto(memberUserId, groupId, member.User.DisplayName, member.Nickname, member.User.AvatarUrl, age, member.User.Pronouns == "private" ? null : member.User.Pronouns, member.User.City, member.User.CountryCode, member.User.Bio, member.Mood, member.StatusText, member.User.AvatarPreset));
}).WithTags("Users").WithName("GetMemberProfile").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/members/{memberUserId:guid}/checkins", async (Guid groupId, Guid memberUserId, int? offset, int? limit, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary) =>
{
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();
    var skip = Math.Max(0, offset ?? 0); var take = Math.Clamp(limit ?? 5, 1, 20);
    var query = db.CheckIns.Include(item => item.User).Where(item => item.GroupId == groupId && item.UserId == memberUserId).OrderByDescending(item => item.CreatedAt);
    var checkIns = await query.Skip(skip).Take(take + 1).ToListAsync();
    var hasMore = checkIns.Count > take; if (hasMore) checkIns.RemoveAt(checkIns.Count - 1);
    return Results.Ok(new CheckInPageDto(await BuildCheckInPosts(db, groupId, checkIns, currentUserId, cloudinary), skip + checkIns.Count, hasMore));
}).WithTags("Users").WithName("GetMemberCheckIns").RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/vlog-map/today", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    return Results.Ok(await BuildVlogMap(db, groupId, cloudinary));
})
    .WithTags("VlogMap")
    .WithName("GetTodayVlogMap")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/vlog-map", async (
    Guid groupId, DateOnly? date, string? timeZone,
    ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary) =>
{
    if (!await IsGroupMember(db, groupId, GetCurrentUserId(principal))) return Results.Forbid();
    var zone = string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone;
    var selected = date ?? DateOnly.FromDateTime(DateTime.UtcNow);
    return Results.Ok(await BuildVlogMap(db, groupId, cloudinary, selected, zone));
})
    .WithTags("VlogMap")
    .WithName("GetVlogMapByDate")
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
    var result = await BuildMoodSync(db, groupId, await GetGroupSettingsEntity(db, groupId), moodAssistant, true);
    var recipients = await db.GroupMembers.Where(item => item.GroupId == groupId)
        .Select(item => item.UserId).ToListAsync();
    foreach (var recipientId in recipients)
        AddNotification(db, recipientId, "mood_sync_complete", "MoodSync đã xong", "Tóm tắt mood của nhóm đã sẵn sàng 👀");
    await db.SaveChangesAsync();
    return Results.Ok(result);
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

app.MapPost("/api/push/devices", async (RegisterPushTokenRequest request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var token = request.Token.Trim();
    var existing = await db.DevicePushTokens.SingleOrDefaultAsync(item => item.Token == token);
    if (existing is null)
    {
        existing = new DevicePushToken { Id = Guid.NewGuid(), Token = token, CreatedAt = DateTimeOffset.UtcNow };
        db.DevicePushTokens.Add(existing);
    }
    existing.UserId = userId;
    existing.Platform = request.Platform.Trim().ToLowerInvariant();
    existing.LastSeenAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithTags("Notifications").WithName("RegisterPushDevice").RequireAuthorization();

app.MapDelete("/api/push/devices", async ([FromQuery] string token, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    await db.DevicePushTokens.Where(item => item.UserId == userId && item.Token == token).ExecuteDeleteAsync();
    return Results.NoContent();
}).WithTags("Notifications").WithName("UnregisterPushDevice").RequireAuthorization();

app.MapGet("/api/notification-preferences", async (ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var item = await db.NotificationPreferences.SingleOrDefaultAsync(value => value.UserId == userId)
        ?? new NotificationPreference { Id = Guid.NewGuid(), UserId = userId };
    return Results.Ok(new NotificationPreferenceDto(item.CheckInReminder, item.MemberCheckIn, item.NewMessage,
        item.MentionReply, item.Invite, item.MoodSyncComplete, item.QuietHoursStart, item.QuietHoursEnd));
}).WithTags("Notifications").WithName("GetNotificationPreferences").RequireAuthorization();

app.MapPut("/api/notification-preferences", async (NotificationPreferenceDto request, ClaimsPrincipal principal, TapMoodDbContext db) =>
{
    var userId = GetCurrentUserId(principal);
    var item = await db.NotificationPreferences.SingleOrDefaultAsync(value => value.UserId == userId);
    if (item is null)
    {
        item = new NotificationPreference { Id = Guid.NewGuid(), UserId = userId };
        db.NotificationPreferences.Add(item);
    }
    item.CheckInReminder = request.CheckInReminder;
    item.MemberCheckIn = request.MemberCheckIn;
    item.NewMessage = request.NewMessage;
    item.MentionReply = request.MentionReply;
    item.Invite = request.Invite;
    item.MoodSyncComplete = request.MoodSyncComplete;
    item.QuietHoursStart = request.QuietHoursStart;
    item.QuietHoursEnd = request.QuietHoursEnd;
    await db.SaveChangesAsync();
    return Results.Ok(request);
}).WithTags("Notifications").WithName("UpdateNotificationPreferences").RequireAuthorization();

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
    var blockedPeerIds = await db.UserBlocks
        .Where(item => item.BlockerUserId == userId || item.BlockedUserId == userId)
        .Select(item => item.BlockerUserId == userId ? item.BlockedUserId : item.BlockerUserId)
        .ToListAsync();
    var members = await db.GroupMembers
        .Include(item => item.User)
        .Where(item =>
            item.GroupId == groupId &&
            item.UserId != userId &&
            !blockedPeerIds.Contains(item.UserId))
        .ToListAsync();
    var messages = await db.ChatMessages.Include(item => item.User).Where(item => item.GroupId == groupId).OrderBy(item => item.CreatedAt).ToListAsync();
    var messageIds = messages.Select(item => item.Id).ToList();
    var reads = await db.ChatMessageReads.Where(item => messageIds.Contains(item.MessageId)).ToListAsync();
    var messageMedia = await db.ChatMedia
        .Where(item => messageIds.Contains(item.MessageId))
        .Select(item => new { item.MessageId, item.MediaType })
        .ToListAsync();
    var result = new List<ConversationSummaryDto>();

    ConversationSummaryDto? Build(IEnumerable<ChatMessage> source, Guid? peerId, string title, string? avatar)
    {
        var list = source.Where(item => !item.Message.StartsWith("[theme:")).ToList();
        if (list.Count == 0) return null;
        var last = list[^1];
        var lastMediaType = messageMedia.FirstOrDefault(item => item.MessageId == last.Id)?.MediaType;
        var hasMedia = lastMediaType is not null;
        var mine = last.UserId == userId;
        var unread = list.Count(item => item.UserId != userId && reads.Any(read => read.MessageId == item.Id && read.UserId == userId && read.ReadAt == null));
        var lastRead = mine && reads.Any(read => read.MessageId == last.Id && read.UserId != userId && read.ReadAt != null);
        var readerId = reads.FirstOrDefault(read => read.MessageId == last.Id && read.UserId != userId && read.ReadAt != null)?.UserId;
        var readerAvatar = readerId.HasValue ? members.FirstOrDefault(member => member.UserId == readerId.Value)?.User?.AvatarUrl : null;
        var mediaLabel = lastMediaType switch
        {
            "video" => "video",
            "gif" => "GIF",
            "audio" => "tin nhắn thoại",
            "raw" => "tệp",
            _ => "ảnh"
        };
        var preview = last.IsRecalled
            ? "Tin nhắn đã được thu hồi"
            : !string.IsNullOrWhiteSpace(last.Message)
                ? (mine ? $"Bạn: {last.Message}" : last.Message)
                : hasMedia
                    ? (mine ? $"Bạn đã gửi một {mediaLabel}." : $"{last.User?.DisplayName ?? title} đã gửi một {mediaLabel}.")
                    : string.Empty;
        return new ConversationSummaryDto(groupId, peerId, title, avatar, preview, last.CreatedAt, unread, mine, hasMedia, lastRead, readerAvatar, lastMediaType, !string.IsNullOrWhiteSpace(last.Message));
    }

    var groupSummary = Build(messages.Where(item => item.RecipientUserId == null), null, group.Name, null);
    result.Add(groupSummary ?? new ConversationSummaryDto(
        groupId, null, group.Name, group.AvatarUrl, string.Empty,
        group.CreatedAt, 0, false, false, false, null));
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

app.MapGet("/api/groups/{groupId:guid}/chat/messages", async (Guid groupId, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime, KlipyGifService klipy, CancellationToken cancellationToken) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var messages = await db.ChatMessages.Include(message => message.User)
        .Where(message => message.GroupId == groupId && message.RecipientUserId == null && !db.ChatMessageHidden.Any(hidden => hidden.MessageId == message.Id && hidden.UserId == currentUserId))
        .OrderBy(message => message.CreatedAt)
        .ToListAsync();

    await MarkMessagesRead(db, messages.Select(message => message.Id), currentUserId, groupId, realtime);
    return Results.Ok(await BuildChatDtos(db, messages, currentUserId, klipy, cancellationToken));
})
    .WithTags("Chat")
    .WithName("GetChatMessages")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/chat/search", async (
    Guid groupId,
    string q,
    Guid? peerUserId,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    KlipyGifService klipy,
    CancellationToken cancellationToken) =>
{
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();
    var queryText = q.Trim();
    if (queryText.Length < 2)
        return Results.BadRequest(ErrorResponse.From(
            "search_query_too_short", "Enter at least two characters."));
    if (queryText.Length > 80)
        return Results.BadRequest(ErrorResponse.From(
            "search_query_too_long", "Search queries are limited to 80 characters."));
    if (peerUserId.HasValue && !await IsGroupMember(db, groupId, peerUserId.Value))
        return Results.NotFound(ErrorResponse.From("member_not_found", "Member was not found."));

    var messages = await db.ChatMessages
        .Include(message => message.User)
        .Where(message =>
            message.GroupId == groupId &&
            !db.ChatMessageHidden.Any(hidden =>
                hidden.MessageId == message.Id && hidden.UserId == currentUserId) &&
            (peerUserId.HasValue
                ? (message.UserId == currentUserId && message.RecipientUserId == peerUserId) ||
                  (message.UserId == peerUserId && message.RecipientUserId == currentUserId)
                : message.RecipientUserId == null) &&
            (EF.Functions.ILike(message.Message, $"%{queryText}%") ||
             db.ChatMedia.Any(media =>
                 media.MessageId == message.Id &&
                 EF.Functions.ILike(media.FileName, $"%{queryText}%"))))
        .OrderByDescending(message => message.CreatedAt)
        .Take(50)
        .ToListAsync();
    return Results.Ok(await BuildChatDtos(db, messages, currentUserId, klipy, cancellationToken));
})
    .WithTags("Chat")
    .WithName("SearchChatMessages")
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
    if (theme is null) return Results.Ok(new ChatThemeDto(groupId, userA, userB, "tapmood", "👍", userId, string.Empty, DateTimeOffset.UtcNow));
    var updater = await db.Users.Where(item => item.Id == theme.UpdatedByUserId).Select(item => item.DisplayName).FirstOrDefaultAsync() ?? string.Empty;
    return Results.Ok(new ChatThemeDto(groupId, userA, userB, theme.ThemeKey, theme.QuickEmoji, theme.UpdatedByUserId, updater, theme.UpdatedAt));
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
        if (await IsBlockedEitherWay(db, userId, request.PeerUserId.Value)) return Results.Forbid();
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
    theme.QuickEmoji = string.IsNullOrWhiteSpace(request.QuickEmoji)
        ? theme.QuickEmoji
        : request.QuickEmoji.Trim();
    theme.UpdatedByUserId = userId;
    theme.UpdatedAt = now;
    var updater = await db.Users.Where(item => item.Id == userId).Select(item => item.DisplayName).FirstAsync();
    var conversation = await GetOrCreateConversation(db, groupId, userId, request.PeerUserId, now);
    var systemMessage = new ChatMessage { Id = Guid.NewGuid(), GroupId = groupId, ConversationId = conversation.Id, UserId = userId, RecipientUserId = request.PeerUserId, Message = $"[theme:{request.ThemeKey}]{updater} đã đổi chủ đề cuộc trò chuyện", CreatedAt = now };
    db.ChatMessages.Add(systemMessage);
    await db.SaveChangesAsync();
    var dto = new ChatThemeDto(groupId, userA, userB, request.ThemeKey, theme.QuickEmoji, userId, updater, now);
    if (request.PeerUserId.HasValue)
    {
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(userId)).SendAsync("chat.theme.changed", dto);
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(request.PeerUserId.Value)).SendAsync("chat.theme.changed", dto);
    }
    else await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId)).SendAsync("chat.theme.changed", dto);
    return Results.Ok(dto);
}).WithTags("Chat").WithName("UpdateChatTheme").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/messages", async (
    Guid groupId,
    SendChatMessageRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    IHubContext<TapMoodRealtimeHub> realtime,
    GroupAuthorizationService authorization,
    AiChatOrchestrator aiChat,
    CancellationToken cancellationToken) =>
{
    if (!await db.Groups.AnyAsync(group => group.Id == groupId)) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    var currentUserId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, currentUserId)) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;
    var mentionError = await ValidateChatMentions(db, groupId, currentUserId, request.Message, request.Mentions);
    if (mentionError is not null) return mentionError;
    var invokesAi = request.Mentions?.Any(item => item.TargetType == "system") == true;
    if (invokesAi && !HasTextOutsideMentions(request.Message, request.Mentions!))
        return Results.BadRequest(ErrorResponse.From("ai_prompt_required", "Add a message after @TapMood AI."));
    if (invokesAi && !await authorization.HasPermissionAsync(
            db, groupId, currentUserId, GroupPermissions.AiInvoke, cancellationToken))
        return Results.Forbid();

    var conversation = await GetOrCreateConversation(db, groupId, currentUserId, null);
    var message = new ChatMessage { Id = Guid.NewGuid(), GroupId = groupId, ConversationId = conversation.Id, UserId = currentUserId, Message = request.Message.Trim(), ReplyToMessageId = request.ReplyToMessageId, CreatedAt = DateTimeOffset.UtcNow };
    db.ChatMessages.Add(message);
    AddChatMentions(db, message.Id, request.Mentions);
    var recipientIds = await db.GroupMembers
        .Where(member => member.GroupId == groupId && member.UserId != currentUserId)
        .Select(member => member.UserId)
        .ToListAsync();
    AddMessageReads(db, message, recipientIds);
    var mentionedUserIds = request.Mentions?
        .Where(item => item.TargetType == "user" && item.TargetUserId.HasValue)
        .Select(item => item.TargetUserId!.Value).ToHashSet() ?? [];
    var mentionsEveryone = request.Mentions?.Any(item => item.TargetType == "everyone") == true;
    var replyUserId = request.ReplyToMessageId.HasValue
        ? await db.ChatMessages.Where(item => item.Id == request.ReplyToMessageId.Value)
            .Select(item => (Guid?)item.UserId).FirstOrDefaultAsync(cancellationToken)
        : null;
    await AddMessageNotifications(db, message, recipientIds, "Tin nhan moi", request.Message.Trim(),
        mentionedUserIds, mentionsEveryone, replyUserId);
    await db.SaveChangesAsync(cancellationToken);
    await db.Entry(message).Reference(item => item.User).LoadAsync(cancellationToken);

    var dto = (await BuildChatDtos(db, [message], currentUserId))[0];
    await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId))
        .SendAsync("chat.message.created", dto with { Status = "received" }, cancellationToken);
    await SendUnreadCounts(realtime, db, recipientIds);
    if (invokesAi)
    {
        var aiMessage = await aiChat.RespondAsync(message, db, cancellationToken);
        if (aiMessage is not null)
        {
            await db.Entry(aiMessage).Reference(item => item.User).LoadAsync(cancellationToken);
            var aiRecipientIds = await db.GroupMembers
                .Where(member => member.GroupId == groupId)
                .Select(member => member.UserId)
                .ToListAsync(cancellationToken);
            AddMessageReads(db, aiMessage, aiRecipientIds);
            await AddMessageNotifications(
                db, aiMessage, [currentUserId], "TapMood AI đã trả lời", aiMessage.Message);
            await db.SaveChangesAsync(cancellationToken);
            await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId))
                .SendAsync("chat.message.created", aiMessage.ToDto("received"), cancellationToken);
            await SendUnreadCounts(realtime, db, aiRecipientIds);
        }
    }
    return Results.Created($"/api/groups/{groupId}/chat/messages/{message.Id}", dto);
})
    .WithTags("Chat")
    .WithName("SendChatMessage")
    .RequireAuthorization();

app.MapGet("/api/groups/{groupId:guid}/chat/private/{peerUserId:guid}/messages", async (Guid groupId, Guid peerUserId, ClaimsPrincipal principal, TapMoodDbContext db, IHubContext<TapMoodRealtimeHub> realtime, KlipyGifService klipy, CancellationToken cancellationToken) =>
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
    return Results.Ok(await BuildChatDtos(db, messages, currentUserId, klipy, cancellationToken));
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
    if (await IsBlockedEitherWay(db, currentUserId, peerUserId))
        return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;
    if (request.ReferencedCheckInId.HasValue)
    {
        var referencedOwner = await db.CheckIns
            .Where(item => item.Id == request.ReferencedCheckInId.Value &&
                           item.GroupId == groupId && item.DeletedAt == null)
            .Select(item => (Guid?)item.UserId).FirstOrDefaultAsync();
        if (referencedOwner != peerUserId)
            return Results.BadRequest(ErrorResponse.From("invalid_checkin_reference",
                "A vlog reply must be sent privately to the vlog owner."));
    }

    var conversation = await GetOrCreateConversation(db, groupId, currentUserId, peerUserId);
    var message = new ChatMessage
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        ConversationId = conversation.Id,
        UserId = currentUserId,
        RecipientUserId = peerUserId,
        Message = request.Message.Trim(),
        ReplyToMessageId = request.ReplyToMessageId,
        ReferencedCheckInId = request.ReferencedCheckInId,
        CreatedAt = DateTimeOffset.UtcNow
    };
    db.ChatMessages.Add(message);
    AddMessageReads(db, message, [peerUserId]);
    await AddMessageNotifications(db, message, [peerUserId], "Tin nhan rieng moi", request.Message.Trim());
    await db.SaveChangesAsync();
    await db.Entry(message).Reference(item => item.User).LoadAsync();

    var dto = (await BuildChatDtos(db, [message], currentUserId))[0];
    await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(peerUserId))
        .SendAsync("chat.message.created", dto with { Status = "received" });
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

app.MapDelete("/api/chat/messages/{messageId:guid}/everyone", async (Guid messageId, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary, CancellationToken cancellationToken) =>
{
    var userId = GetCurrentUserId(principal);
    var message = await db.ChatMessages.FindAsync(messageId);
    if (message is null) return Results.NotFound();
    if (message.UserId != userId) return Results.Forbid();
    message.IsRecalled = true;
    message.Message = string.Empty;
    var recalledMedia = await db.ChatMedia.Where(item => item.MessageId == messageId).ToListAsync(cancellationToken);
    db.ChatMedia.RemoveRange(recalledMedia);
    db.ChatReactions.RemoveRange(db.ChatReactions.Where(item => item.MessageId == messageId));
    await db.SaveChangesAsync();
    foreach (var item in recalledMedia)
        await cloudinary.DeleteAsync(item.PublicId, item.MediaType, cancellationToken);
    return Results.NoContent();
}).WithTags("Chat").WithName("RecallChatMessage").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/media/jobs", async (Guid groupId, HttpRequest request, ClaimsPrincipal principal, TapMoodDbContext db, ChatMediaJobQueue jobs, CancellationToken cancellationToken) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!request.HasFormContentType)
        return Results.BadRequest(ErrorResponse.From("form_required", "Use multipart form data."));
    var form = await request.ReadFormAsync(cancellationToken);
    if (form.Files.Count is < 1 or > 10)
        return Results.BadRequest(ErrorResponse.From("media_count", "Choose between 1 and 10 videos."));
    var videoCount = form.Files.Count(file =>
        ChatMediaPolicy.IsVideoContentType(file.ContentType));
    if (videoCount > 0 && (videoCount != 1 || form.Files.Count != 1))
        return Results.BadRequest(ErrorResponse.From(
            "video_single_attachment",
            "Mỗi tin nhắn chỉ được gửi một video và không kèm tệp khác."));
    Guid? recipientId = Guid.TryParse(form["recipientUserId"], out var parsedRecipient) ? parsedRecipient : null;
    if (recipientId is not null &&
        (!await IsGroupMember(db, groupId, recipientId.Value) || recipientId == userId))
        return Results.Forbid();
    if (recipientId.HasValue && await IsBlockedEitherWay(db, userId, recipientId.Value))
        return Results.Forbid();
    var jobTypes = new[]
    {
        "video/mp4", "video/quicktime", "video/webm", "image/gif",
        "image/jpeg", "image/png", "image/webp", "image/heic", "image/heif",
        "audio/mp4", "audio/m4a", "audio/aac", "audio/webm", "audio/ogg", "audio/mpeg", "audio/wav", "audio/x-wav",
        "application/pdf", "application/msword",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.ms-excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.ms-powerpoint", "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "text/plain", "application/zip", "application/x-zip-compressed"
    };
    if (form.Files.Any(file =>
        file.Length <= 0 ||
        !jobTypes.Contains(file.ContentType, StringComparer.OrdinalIgnoreCase) ||
        file.Length > (ChatMediaPolicy.IsVideoContentType(file.ContentType)
            ? ChatMediaPolicy.MaxVideoBytes
            : file.ContentType == "image/gif"
                ? ChatMediaPolicy.MaxGifBytes
                : (file.ContentType.StartsWith("image/") ? 15L : 25L) * 1024 * 1024)))
        return Results.BadRequest(ErrorResponse.From("media_invalid", "Media không đúng định dạng hoặc vượt giới hạn dung lượng."));
    var inputs = new List<QueuedMediaFile>();
    try
    {
        var root = jobs.StorageRoot;
        Directory.CreateDirectory(root);
        foreach (var file in form.Files)
        {
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (extension.Length > 8) extension = ".bin";
            var path = Path.Combine(root, $"{Guid.NewGuid():N}{extension}");
            await using var output = File.Create(path);
            await file.CopyToAsync(output, cancellationToken);
            inputs.Add(new(path, file.FileName, file.ContentType, file.Length));
        }
        var job = new ChatMediaJobRequest(
            Guid.NewGuid(), groupId, userId, recipientId,
            Guid.TryParse(form["replyToMessageId"], out var replyId) ? replyId : null,
            form["message"].ToString().Trim(), inputs);
        if (!await jobs.EnqueueAsync(job, db, cancellationToken))
        {
            foreach (var input in inputs) File.Delete(input.Path);
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }
        return Results.Accepted($"/api/chat/media/jobs/{job.Id}",
            new ChatMediaJobSnapshot(job.Id, "queued", "optimizing", null, null));
    }
    catch
    {
        foreach (var input in inputs)
        {
            try { File.Delete(input.Path); } catch { }
        }
        throw;
    }
})
    .DisableAntiforgery()
    .WithTags("Chat")
    .WithName("CreateChatMediaJob")
    .RequireAuthorization();

app.MapGet("/api/chat/media/jobs/{jobId:guid}", async (Guid jobId, ClaimsPrincipal principal, ChatMediaJobQueue jobs, CancellationToken cancellationToken) =>
{
    var job = await jobs.GetAsync(jobId, GetCurrentUserId(principal), cancellationToken);
    return job is null ? Results.NotFound() : Results.Ok(job);
}).WithTags("Chat").WithName("GetChatMediaJob").RequireAuthorization();

app.MapDelete("/api/chat/media/jobs/{jobId:guid}", async (Guid jobId, ClaimsPrincipal principal, ChatMediaJobQueue jobs, CancellationToken cancellationToken) =>
{
    var job = await jobs.GetAsync(jobId, GetCurrentUserId(principal), cancellationToken);
    if (job is null) return Results.NotFound();
    return await jobs.CancelAsync(jobId, GetCurrentUserId(principal), cancellationToken)
        ? Results.NoContent()
        : Results.Conflict();
}).WithTags("Chat").WithName("CancelChatMediaJob").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/gifs", async (
    Guid groupId,
    SendChatGifRequest request,
    ClaimsPrincipal principal,
    TapMoodDbContext db,
    IHubContext<TapMoodRealtimeHub> realtime,
    CancellationToken cancellationToken) =>
{
    var validation = Validate(request);
    if (validation is not null) return validation;
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (request.RecipientUserId.HasValue &&
        (request.RecipientUserId == userId ||
         !await IsGroupMember(db, groupId, request.RecipientUserId.Value) ||
         await IsBlockedEitherWay(db, userId, request.RecipientUserId.Value)))
        return Results.Forbid();

    static bool IsKlipyMediaUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("klipy.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".klipy.com", StringComparison.OrdinalIgnoreCase));

    if (!IsKlipyMediaUrl(request.Url) || !IsKlipyMediaUrl(request.PreviewUrl))
        return Results.BadRequest(ErrorResponse.From("gif_url_invalid", "GIF must use a KLIPY media URL."));

    var conversation = await GetOrCreateConversation(db, groupId, userId, request.RecipientUserId);
    var message = new ChatMessage
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        ConversationId = conversation.Id,
        UserId = userId,
        RecipientUserId = request.RecipientUserId,
        Message = string.Empty,
        ReplyToMessageId = request.ReplyToMessageId,
        CreatedAt = DateTimeOffset.UtcNow
    };
    db.ChatMessages.Add(message);
    db.ChatMedia.Add(new ChatMedia
    {
        Id = Guid.NewGuid(),
        MessageId = message.Id,
        Url = request.Url.Trim(),
        PreviewUrl = request.PreviewUrl.Trim(),
        PublicId = string.Empty,
        MediaType = "gif",
        FileName = $"klipy-{request.ProviderMediaId.Trim()}.gif",
        SizeBytes = 0,
        Status = "ready",
        Width = request.Width,
        Height = request.Height,
        Provider = "klipy",
        ProviderMediaId = request.ProviderMediaId.Trim(),
        ProviderMetadataRefreshedAt = DateTimeOffset.UtcNow
    });
    var recipients = request.RecipientUserId is { } recipientId
        ? new List<Guid> { recipientId }
        : await db.GroupMembers
            .Where(member => member.GroupId == groupId && member.UserId != userId)
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);
    AddMessageReads(db, message, recipients);
    await AddMessageNotifications(
        db, message, recipients,
        request.RecipientUserId is null ? "GIF mới trong nhóm" : "GIF mới",
        "Đã gửi một GIF");
    await db.SaveChangesAsync(cancellationToken);
    await db.Entry(message).Reference(item => item.User).LoadAsync(cancellationToken);
    var dto = (await BuildChatDtos(db, [message], userId))[0];
    if (request.RecipientUserId is null)
        await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(groupId))
            .SendAsync("chat.message.created", dto with { Status = "received" }, cancellationToken);
    else
    {
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(request.RecipientUserId.Value))
            .SendAsync("chat.message.created", dto with { Status = "received" }, cancellationToken);
        await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(userId))
            .SendAsync("chat.message.created", dto, cancellationToken);
    }
    await SendUnreadCounts(realtime, db, recipients);
    return Results.Created($"/api/chat/messages/{message.Id}", dto);
}).WithTags("Chat").WithName("SendChatGif").RequireAuthorization();

app.MapPost("/api/groups/{groupId:guid}/chat/media", async (Guid groupId, HttpRequest request, ClaimsPrincipal principal, TapMoodDbContext db, CloudinaryMediaService cloudinary, MediaProcessingService mediaProcessor, IHubContext<TapMoodRealtimeHub> realtime, CancellationToken cancellationToken) =>
{
    var userId = GetCurrentUserId(principal);
    if (!await IsGroupMember(db, groupId, userId)) return Results.Forbid();
    if (!request.HasFormContentType) return Results.BadRequest(ErrorResponse.From("form_required", "Use multipart form data."));
    var form = await request.ReadFormAsync(cancellationToken);
    if (form.Files.Count is < 1 or > 10) return Results.BadRequest(ErrorResponse.From("media_count", "Choose between 1 and 10 files."));
    var videoCount = form.Files.Count(file =>
        ChatMediaPolicy.IsVideoContentType(file.ContentType));
    if (videoCount > 0 && (videoCount != 1 || form.Files.Count != 1))
        return Results.BadRequest(ErrorResponse.From(
            "video_single_attachment",
            "Mỗi tin nhắn chỉ được gửi một video và không kèm tệp khác."));
    Guid? recipientId = Guid.TryParse(form["recipientUserId"], out var parsedRecipient) ? parsedRecipient : null;
    if (recipientId is not null && (!await IsGroupMember(db, groupId, recipientId.Value) || recipientId == userId)) return Results.Forbid();
    if (recipientId.HasValue && await IsBlockedEitherWay(db, userId, recipientId.Value))
        return Results.Forbid();
    var uploads = new List<(IFormFile File, CloudinaryMedia Upload)>();
    try
    {
        foreach (var file in form.Files)
        {
            var video = file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                file.ContentType.Equals("image/gif", StringComparison.OrdinalIgnoreCase);
            await using var optimized = await mediaProcessor.ProcessAsync(
                file,
                video ? MediaPurpose.ChatVideo : MediaPurpose.ChatImage,
                cancellationToken);
            var upload = await cloudinary.UploadAsync(
                optimized,
                $"tapmood/chat/{groupId:N}/{userId:N}/{Guid.NewGuid():N}",
                true,
                cancellationToken);
            uploads.Add((file, upload with
            {
                Url = cloudinary.CreateDeliveryUrl(upload.Url, upload.PublicId, upload.ResourceType)
            }));
        }
    }
    catch (MediaProcessingException error)
    {
        foreach (var item in uploads)
            await cloudinary.DeleteAsync(item.Upload.PublicId, item.Upload.ResourceType, cancellationToken);
        return Results.BadRequest(ErrorResponse.From(error.Code, error.Message));
    }
    var text = form["message"].ToString().Trim();
    if (text.Length > 1000) return Results.BadRequest(ErrorResponse.From("message_length", "Message can be at most 1000 characters."));
    var conversation = await GetOrCreateConversation(db, groupId, userId, recipientId);
    var message = new ChatMessage { Id = Guid.NewGuid(), GroupId = groupId, ConversationId = conversation.Id, UserId = userId, RecipientUserId = recipientId, Message = text, ReplyToMessageId = Guid.TryParse(form["replyToMessageId"], out var replyId) ? replyId : null, CreatedAt = DateTimeOffset.UtcNow };
    db.ChatMessages.Add(message);
    foreach (var item in uploads) db.ChatMedia.Add(new ChatMedia
    {
        Id = Guid.NewGuid(),
        MessageId = message.Id,
        Url = item.Upload.Url,
        PublicId = item.Upload.PublicId,
        MediaType = item.Upload.ResourceType,
        PreviewUrl = item.Upload.ResourceType == "video"
            ? cloudinary.CreateVideoThumbnailUrl(item.Upload.PublicId)
            : null,
        FileName = item.File.FileName,
        SizeBytes = item.Upload.SizeBytes,
        Status = item.Upload.Status,
        Width = item.Upload.Width,
        Height = item.Upload.Height,
        DurationMs = item.Upload.DurationMs
    });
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
    var group = await db.Groups.FindAsync(groupId);
    if (group is null) return Results.NotFound(ErrorResponse.From("group_not_found", "Group was not found."));
    if (group.OwnerUserId != GetCurrentUserId(principal)) return Results.Forbid();

    var validation = Validate(request);
    if (validation is not null) return validation;

    var settings = await GetGroupSettingsEntity(db, groupId);
    settings.CheckInIntervalMinutes = request.CheckInIntervalMinutes;
    settings.SharePreciseLocation = request.SharePreciseLocation;
    settings.EnableNotifications = request.EnableNotifications;
    settings.AutoGenerateMoodSync = request.AutoGenerateMoodSync;
    settings.DailyVlogMergeTime = request.DailyVlogMergeTime.Trim();
    if (request.CheckInSlotTimes is { Count: > 0 })
    {
        var slots = request.CheckInSlotTimes.Select(item => item.Trim()).Distinct().Order().ToList();
        if (slots.Count > 12 || slots.Any(item => !TimeOnly.TryParseExact(item, "HH:mm", out _)))
            return Results.BadRequest(ErrorResponse.From("invalid_checkin_slots",
                "Provide 1-12 unique check-in slots using HH:mm."));
        var parsedSlots = slots.Select(item => TimeOnly.ParseExact(item, "HH:mm")).ToList();
        var anchor = parsedSlots.Min();
        if (parsedSlots.Any(slot => (slot.Hour * 60 + slot.Minute - (anchor.Hour * 60 + anchor.Minute)) % request.CheckInIntervalMinutes != 0))
            return Results.BadRequest(ErrorResponse.From("checkin_slots_do_not_match_cycle",
                "Check-in slots must follow the selected cycle from the earliest slot without crossing midnight."));
        settings.CheckInSlotTimes = string.Join(',', slots);
    }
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

static async Task<Conversation> GetOrCreateConversation(
    TapMoodDbContext db,
    Guid groupId,
    Guid currentUserId,
    Guid? peerUserId,
    DateTimeOffset? createdAt = null)
{
    var type = peerUserId.HasValue ? "private" : "group";
    var directKey = peerUserId.HasValue
        ? string.Join(':', new[] { currentUserId, peerUserId.Value }.Order())
        : null;
    var conversation = await db.Conversations.SingleOrDefaultAsync(item =>
        item.GroupId == groupId &&
        item.Type == type &&
        item.DirectKey == directKey);
    if (conversation is not null) return conversation;

    conversation = new Conversation
    {
        Id = Guid.NewGuid(),
        GroupId = groupId,
        Type = type,
        DirectKey = directKey,
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow
    };
    db.Conversations.Add(conversation);
    var participantIds = peerUserId.HasValue
        ? new[] { currentUserId, peerUserId.Value }
        : await db.GroupMembers.Where(item => item.GroupId == groupId)
            .Select(item => item.UserId).ToArrayAsync();
    foreach (var participantId in participantIds.Distinct())
        db.ConversationParticipants.Add(new ConversationParticipant
        {
            ConversationId = conversation.Id,
            UserId = participantId,
            JoinedAt = conversation.CreatedAt
        });
    return conversation;
}

static Task<bool> IsBlockedEitherWay(TapMoodDbContext db, Guid userA, Guid userB) =>
    db.UserBlocks.AnyAsync(item =>
        (item.BlockerUserId == userA && item.BlockedUserId == userB) ||
        (item.BlockerUserId == userB && item.BlockedUserId == userA));

static async Task<bool> HasTransparentAlphaAsync(
    IFormFile file,
    CancellationToken cancellationToken)
{
    await using var stream = file.OpenReadStream();
    using var buffer = new MemoryStream();
    await stream.CopyToAsync(buffer, cancellationToken);
    var bytes = buffer.ToArray();
    if (file.ContentType == "image/png")
    {
        if (bytes.Length < 26) return false;
        var colorType = bytes[25];
        if (colorType is 4 or 6) return true;
        return System.Text.Encoding.ASCII.GetString(bytes).Contains("tRNS");
    }
    if (file.ContentType == "image/webp")
    {
        if (bytes.Length < 16) return false;
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        if (text.Contains("ALPH")) return true;
        return text.Contains("VP8X") && bytes.Length > 20 && (bytes[20] & 0x10) != 0;
    }
    return false;
}

static async Task<bool> CanManageRoleAsync(
    TapMoodDbContext db,
    Guid groupId,
    Guid userId,
    int targetPosition)
{
    var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(item =>
        item.Id == groupId);
    if (group?.OwnerUserId == userId) return true;
    var memberId = await db.GroupMembers
        .Where(item => item.GroupId == groupId && item.UserId == userId)
        .Select(item => (Guid?)item.Id).SingleOrDefaultAsync();
    if (!memberId.HasValue) return false;
    var actorTop = await db.GroupRoles
        .Where(role => db.GroupMemberRoles.Any(link =>
            link.GroupMemberId == memberId.Value && link.RoleId == role.Id))
        .MinAsync(role => (int?)role.Position);
    return actorTop.HasValue && targetPosition > actorTop.Value;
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

static GroupRoleDto ToRoleDto(GroupRole role, IEnumerable<RolePermission> permissions) =>
    new(
        role.Id,
        role.Name,
        role.Color,
        role.IsLeader,
        role.IsSystem,
        role.Position,
        permissions
            .Where(item => item.RoleId == role.Id)
            .Select(item => $"{item.Resource}:{item.Action}")
            .OrderBy(item => item)
            .ToArray(),
        role.IconEmoji,
        role.IconUrl);

static ContentReportDto ToReportDto(ContentReport report) =>
    new(
        report.Id, report.GroupId, report.ReporterUserId, report.ReportedUserId,
        report.TargetType, report.TargetId, report.Reason, report.Details,
        report.Status, report.CreatedAt, report.ResolvedByUserId,
        report.ResolvedAt, report.ResolutionNote);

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

static async Task AddMessageNotifications(
    TapMoodDbContext db,
    ChatMessage message,
    IEnumerable<Guid> recipientIds,
    string title,
    string body,
    IReadOnlySet<Guid>? mentionedUserIds = null,
    bool mentionsEveryone = false,
    Guid? replyUserId = null)
{
    var settings = await GetGroupSettingsEntity(db, message.GroupId);
    if (!settings.EnableNotifications) return;

    foreach (var recipientId in recipientIds.Distinct())
    {
        var type = mentionsEveryone ||
                   mentionedUserIds?.Contains(recipientId) == true ||
                   replyUserId == recipientId
            ? "mention_reply"
            : "new_message";
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(),
            UserId = recipientId,
            Title = title,
            Body = body.Length > 180 ? $"{body[..180]}..." : body,
            Type = type,
            PushStatus = "pending",
            PushAvailableAt = DateTimeOffset.UtcNow,
            IsRead = false,
            CreatedAt = DateTimeOffset.UtcNow
        });
    }
}

static void AddNotification(TapMoodDbContext db, Guid userId, string type, string title, string body)
{
    db.Notifications.Add(new Notification
    {
        Id = Guid.NewGuid(), UserId = userId, Type = type, Title = title, Body = body,
        CreatedAt = DateTimeOffset.UtcNow, PushStatus = "pending", PushAvailableAt = DateTimeOffset.UtcNow
    });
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

static async Task<List<ChatMessageDto>> BuildChatDtos(
    TapMoodDbContext db,
    List<ChatMessage> messages,
    Guid currentUserId,
    KlipyGifService? klipy = null,
    CancellationToken cancellationToken = default)
{
    var ids = messages.Select(item => item.Id).ToArray();
    var media = await db.ChatMedia.Where(item => ids.Contains(item.MessageId)).ToListAsync(cancellationToken);
    if (klipy is not null)
        await klipy.RefreshExpiredAsync(db, media, cancellationToken);
    var reactions = await db.ChatReactions.Where(item => ids.Contains(item.MessageId)).ToListAsync();
    var pins = await db.ChatMessagePins.Where(item => ids.Contains(item.MessageId)).ToListAsync();
    var reads = await db.ChatMessageReads.Include(item => item.User)
        .Where(item => ids.Contains(item.MessageId) && item.ReadAt != null)
        .ToListAsync();
    var mentions = await db.ChatMentions.Where(item => ids.Contains(item.MessageId))
        .OrderBy(item => item.Start).ToListAsync();
    var referenceIds = messages.Select(item => item.ReferencedCheckInId).Where(item => item.HasValue)
        .Select(item => item!.Value).Distinct().ToArray();
    var references = await db.CheckIns.Include(item => item.User)
        .Where(item => referenceIds.Contains(item.Id)).ToListAsync();
    return messages.Select(message => new ChatMessageDto(
        message.Id, message.GroupId, message.UserId, message.RecipientUserId,
        message.User?.DisplayName ?? string.Empty, message.Message, MessageStatus(message, currentUserId),
        message.CreatedAt, message.ReplyToMessageId, message.IsRecalled,
        media.Where(item => item.MessageId == message.Id).Select(item => new ChatMediaDto(
            item.Id, item.Url, item.MediaType, item.FileName, item.SizeBytes,
            item.Status, item.Width, item.Height, item.DurationMs,
            item.PreviewUrl, item.Provider, item.ProviderMediaId)).ToList(),
        reactions.Where(item => item.MessageId == message.Id).GroupBy(item => item.Emoji)
            .Select(group => new ChatReactionDto(group.Key, group.Count(), group.Any(item => item.UserId == currentUserId))).ToList(),
        pins.Any(item => item.MessageId == message.Id), pins.Any(item => item.MessageId == message.Id && item.UserId == currentUserId),
        reads.Where(item => item.MessageId == message.Id)
            .Select(item => new ChatReadByDto(item.UserId, item.User?.DisplayName ?? string.Empty, item.User?.AvatarUrl, item.ReadAt!.Value)).ToList(),
        message.User?.AvatarUrl,
        message.IsAiGenerated,
        message.AiModel,
        mentions.Where(item => item.MessageId == message.Id)
            .Select(item => new ChatMentionDto(item.Id, item.TargetType, item.TargetUserId,
                item.Label, item.Start, item.Length)).ToList(),
        references.Where(item => item.Id == message.ReferencedCheckInId)
            .Select(item => new CheckInReferenceDto(
                item.Id, item.UserId, item.User?.DisplayName ?? string.Empty,
                item.User?.AvatarUrl, item.Mood,
                item.DeletedAt == null ? item.Note ?? string.Empty : string.Empty,
                item.DeletedAt == null ? item.VideoUrl : string.Empty,
                item.CreatedAt, item.DeletedAt == null))
            .FirstOrDefault(),
        message.SystemKey,
        message.SystemDataJson
    )).ToList();
}

static void AddChatMentions(TapMoodDbContext db, Guid messageId, IEnumerable<ChatMentionInputDto>? mentions)
{
    if (mentions is null) return;
    foreach (var mention in mentions)
    {
        db.ChatMentions.Add(new ChatMention
        {
            Id = Guid.NewGuid(),
            MessageId = messageId,
            TargetType = mention.TargetType,
            TargetUserId = mention.TargetUserId,
            Label = mention.Label,
            Start = mention.Start,
            Length = mention.Length
        });
    }
}

static async Task<IResult?> ValidateChatMentions(
    TapMoodDbContext db,
    Guid groupId,
    Guid senderId,
    string message,
    List<ChatMentionInputDto>? mentions)
{
    if (mentions is null || mentions.Count == 0) return null;
    if (mentions.Count > 30)
        return Results.BadRequest(ErrorResponse.From("too_many_mentions", "A message can contain at most 30 mentions."));

    var memberIds = await db.GroupMembers.Where(item => item.GroupId == groupId)
        .Select(item => item.UserId).ToHashSetAsync();
    var occupiedUntil = -1;
    foreach (var mention in mentions.OrderBy(item => item.Start))
    {
        if (mention.Start < occupiedUntil || mention.Start + mention.Length > message.Length ||
            !string.Equals(message.Substring(mention.Start, mention.Length), mention.Label, StringComparison.Ordinal))
            return Results.BadRequest(ErrorResponse.From("invalid_mention_range", "Mention metadata does not match the message."));
        if (mention.TargetType == "user" &&
            (!mention.TargetUserId.HasValue || mention.TargetUserId == senderId || !memberIds.Contains(mention.TargetUserId.Value)))
            return Results.BadRequest(ErrorResponse.From("invalid_mention_target", "Mentioned user is not an eligible group member."));
        if (mention.TargetType != "user" && mention.TargetUserId.HasValue)
            return Results.BadRequest(ErrorResponse.From("invalid_mention_target", "System mentions cannot target a user."));
        occupiedUntil = mention.Start + mention.Length;
    }
    return null;
}

static bool HasTextOutsideMentions(string message, IEnumerable<ChatMentionInputDto> mentions)
{
    var remaining = message;
    foreach (var mention in mentions.OrderByDescending(item => item.Start))
        remaining = remaining.Remove(mention.Start, mention.Length);
    return !string.IsNullOrWhiteSpace(remaining);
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

static void SetAuthCookies(HttpContext http, AuthResultDto result)
{
    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var cookieName = configuration["Jwt:CookieName"] ?? "tapmood.jwt";
    var refreshCookieName = configuration["Jwt:RefreshCookieName"] ?? "tapmood.refresh";
    var sameSiteValue = configuration["Jwt:CookieSameSite"] ?? "Lax";
    var sameSite = Enum.TryParse<SameSiteMode>(sameSiteValue, true, out var parsedSameSite)
        ? parsedSameSite
        : SameSiteMode.Lax;
    var secure = bool.TryParse(configuration["Jwt:CookieSecure"], out var parsedSecure)
        ? parsedSecure
        : http.Request.IsHttps;
    var domain = configuration["Jwt:CookieDomain"];

    var options = new CookieOptions
    {
        HttpOnly = true,
        Secure = secure,
        SameSite = sameSite,
        Domain = string.IsNullOrWhiteSpace(domain) ? null : domain,
        Path = "/",
        Expires = result.AccessTokenExpiresAt
    };
    http.Response.Cookies.Append(cookieName, result.Token, options);
    if (!string.IsNullOrWhiteSpace(result.RefreshToken))
    {
        options.Path = "/api/auth";
        options.Expires = DateTimeOffset.UtcNow.AddDays(Math.Clamp(
            configuration.GetValue("Jwt:RefreshTokenDays", 30), 1, 90));
        http.Response.Cookies.Append(refreshCookieName, result.RefreshToken, options);
    }
}

static string? GetRefreshToken(HttpContext http, string? requestToken)
{
    if (!string.IsNullOrWhiteSpace(requestToken)) return requestToken;
    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var name = configuration["Jwt:RefreshCookieName"] ?? "tapmood.refresh";
    return http.Request.Cookies.TryGetValue(name, out var cookie) ? cookie : null;
}

static AuthResultDto ClientAuthResult(HttpContext http, AuthResultDto result) =>
    string.Equals(
        http.Request.Headers["X-TapMood-Client"],
        "native",
        StringComparison.OrdinalIgnoreCase)
        ? result
        : result with { RefreshToken = null };

static void ClearAuthCookies(HttpContext http)
{
    var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
    var cookieName = configuration["Jwt:CookieName"] ?? "tapmood.jwt";
    var refreshCookieName = configuration["Jwt:RefreshCookieName"] ?? "tapmood.refresh";
    var domain = configuration["Jwt:CookieDomain"];
    http.Response.Cookies.Delete(cookieName, new CookieOptions
    {
        Domain = string.IsNullOrWhiteSpace(domain) ? null : domain,
        Path = "/"
    });
    http.Response.Cookies.Delete(refreshCookieName, new CookieOptions
    {
        Domain = string.IsNullOrWhiteSpace(domain) ? null : domain,
        Path = "/api/auth"
    });
}

static async Task BackfillDevPasswords(TapMoodDbContext db)
{
    var users = await db.Users
        .Where(user =>
            user.PasswordHash == "" &&
            user.AuthProvider == "password" &&
            user.DeletedAt == null)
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

static async Task<List<CheckInPostDto>> BuildCheckInPosts(TapMoodDbContext db, Guid groupId, List<CheckIn> checkIns, Guid currentUserId, CloudinaryMediaService cloudinary)
{
    var ids = checkIns.Select(item => item.Id).ToArray();
    var nicknames = await db.GroupMembers.Where(item => item.GroupId == groupId).ToDictionaryAsync(item => item.UserId, item => item.Nickname);
    var reactions = await db.CheckInReactions.Where(item => ids.Contains(item.CheckInId)).ToListAsync();
    var allComments = await db.CheckInComments.Include(item => item.User).Where(item => ids.Contains(item.CheckInId)).OrderByDescending(item => item.CreatedAt).ToListAsync();
    var posts = await Task.WhenAll(checkIns.Select(async checkIn =>
    {
        var shared = checkIn.User?.ShareLocationOnVlogMap == true && checkIn.Latitude.HasValue && checkIn.Longitude.HasValue;
        var checkInReactions = reactions.Where(item => item.CheckInId == checkIn.Id).GroupBy(item => item.Emoji)
            .Select(group => new CheckInReactionDto(group.Key, group.Count(), group.Any(item => item.UserId == currentUserId))).ToList();
        var comments = allComments.Where(item => item.CheckInId == checkIn.Id).ToList();
        var latest = comments.Take(3).Select(item => new CheckInCommentDto(item.Id, item.UserId, item.User?.DisplayName ?? string.Empty, item.User?.AvatarUrl, item.Content, item.CreatedAt, item.UserId == currentUserId)).ToList();
        return new CheckInPostDto(checkIn.Id, checkIn.GroupId, checkIn.UserId, checkIn.User?.DisplayName ?? string.Empty,
            nicknames.GetValueOrDefault(checkIn.UserId) ?? string.Empty, checkIn.User?.AvatarUrl, checkIn.Mood, checkIn.Note ?? string.Empty,
            shared ? checkIn.PlaceName : null, cloudinary.CreateDeliveryUrl(checkIn.VideoUrl, checkIn.CloudinaryPublicId, checkIn.CloudinaryResourceType), checkIn.CreatedAt, shared, shared ? checkIn.Latitude : null, shared ? checkIn.Longitude : null,
            checkIn.UserId == currentUserId, checkInReactions, comments.Count, latest,
            checkIn.SlotTime);
    }));
    return posts.ToList();
}

static async Task<VlogMapDto> BuildVlogMap(
    TapMoodDbContext db,
    Guid groupId,
    CloudinaryMediaService cloudinary,
    DateOnly? selectedDate = null,
    string timeZoneId = "UTC")
{
    var selected = selectedDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
    var (today, tomorrow) = DateRange(selected, timeZoneId);
    var checkIns = await db.CheckIns.Include(checkIn => checkIn.User)
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.DeletedAt == null &&
                          checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .OrderBy(checkIn => checkIn.CreatedAt)
        .ToListAsync();
    var nicknames = await db.GroupMembers.Where(member => member.GroupId == groupId)
        .ToDictionaryAsync(member => member.UserId, member => member.Nickname);

    var stops = (await Task.WhenAll(checkIns.Select(async checkIn => new VlogMapStopDto(
        checkIn.Id,
        checkIn.UserId,
        checkIn.User?.DisplayName ?? string.Empty,
        nicknames.GetValueOrDefault(checkIn.UserId) ?? string.Empty,
        checkIn.User?.AvatarUrl,
        checkIn.User?.ShareLocationOnVlogMap == true ? checkIn.PlaceName : null,
        checkIn.Note ?? string.Empty,
        checkIn.Mood,
        cloudinary.CreateDeliveryUrl(checkIn.VideoUrl, checkIn.CloudinaryPublicId, checkIn.CloudinaryResourceType),
        checkIn.User?.ShareLocationOnVlogMap == true ? checkIn.Latitude : null,
        checkIn.User?.ShareLocationOnVlogMap == true ? checkIn.Longitude : null,
        checkIn.CreatedAt,
        checkIn.User?.ShareLocationOnVlogMap == true && checkIn.Latitude.HasValue && checkIn.Longitude.HasValue,
        checkIn.SlotTime)))).ToList();

    var distance = stops
        .Where(stop => stop.IsLocationShared)
        .GroupBy(stop => stop.UserId)
        .Sum(group => EstimateDistanceKm(group.OrderBy(stop => stop.CheckedInAt).ToList()));
    var settings = await GetGroupSettingsEntity(db, groupId);
    return new VlogMapDto(groupId,
        new DateTimeOffset(selected.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        stops.Count, Math.Round(distance, 1), stops,
        ParseCheckInSlots(settings.CheckInSlotTimes));
}

static async Task<MoodSyncDto> BuildMoodSync(TapMoodDbContext db, Guid groupId, AppSettings settings, GeminiMoodAssistantService moodAssistant, bool generated = false, bool includeAi = true)
{
    var (today, tomorrow) = TodayRange();
    var checkIns = await db.CheckIns
        .Where(checkIn => checkIn.GroupId == groupId && checkIn.CreatedAt >= today && checkIn.CreatedAt < tomorrow)
        .ToListAsync();
    var moods = checkIns.Select(checkIn => checkIn.Mood).Distinct().DefaultIfEmpty(MoodType.Neutral).ToArray();

    var fallbackSummary = checkIns.Count == 0
        ? "Nhóm chưa có check-in mới. MoodSync sẽ cập nhật khi có dữ liệu."
        : $"Nhóm đang có {checkIns.Count} check-in hôm nay, mood nổi bật: {string.Join(", ", moods)}.";
    var aiSummary = includeAi ? await moodAssistant.CreateInsightAsync(checkIns) : null;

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

static List<string> ParseCheckInSlots(string value) =>
    value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(item => TimeOnly.TryParseExact(item, "HH:mm", out _))
        .Distinct().Order().DefaultIfEmpty("12:00").ToList();

static string NearestCheckInSlot(
    DateTimeOffset now,
    string timeZoneId,
    IReadOnlyList<string> slots)
{
    TimeZoneInfo zone;
    try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
    catch { zone = TimeZoneInfo.Utc; }
    var local = TimeZoneInfo.ConvertTime(now, zone).TimeOfDay;
    return slots.MinBy(item =>
    {
        var time = TimeOnly.ParseExact(item, "HH:mm").ToTimeSpan();
        return Math.Abs((time - local).TotalMinutes);
    }) ?? "12:00";
}

static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) LocalDate(
    DateTimeOffset now,
    string timeZoneId)
{
    TimeZoneInfo zone;
    try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
    catch { zone = TimeZoneInfo.Utc; }
    var local = TimeZoneInfo.ConvertTime(now, zone);
    var startLocal = DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified);
    var start = TimeZoneInfo.ConvertTimeToUtc(startLocal, zone);
    return (new DateTimeOffset(start), new DateTimeOffset(start.AddDays(1)));
}

static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) DateRange(
    DateOnly date,
    string timeZoneId)
{
    TimeZoneInfo zone;
    try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
    catch { zone = TimeZoneInfo.Utc; }
    var startLocal = DateTime.SpecifyKind(
        date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
    return (
        new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(startLocal, zone)),
        new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(startLocal.AddDays(1), zone)));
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

static string NormalizeGoogleLocale(string? locale) =>
    locale?.StartsWith("vi", StringComparison.OrdinalIgnoreCase) == true
        ? "vi"
        : "en";

static bool IsValidGroupCapacity(int capacity) =>
    capacity is 1 or 2 or 3 or 4 or 20;

static string NormalizeGroupAvatarPreset(string? preset)
{
    var value = preset?.Trim().ToLowerInvariant();
    return value is "violet" or "indigo" or "cyan" or "teal" or "emerald"
        or "lime" or "rose" or "fuchsia" or "blue" or "slate"
        ? value
        : "violet";
}

public partial class Program;
