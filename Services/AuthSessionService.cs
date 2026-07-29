using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Contracts;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class AuthSessionService(
    JwtTokenService jwt,
    IConfiguration configuration)
{
    public async Task<AuthResultDto> CreateAsync(
        User user,
        HttpContext http,
        TapMoodDbContext db,
        CancellationToken cancellationToken = default)
    {
        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var now = DateTimeOffset.UtcNow;
        db.RefreshSessions.Add(new RefreshSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = Hash(refreshToken),
            CreatedAt = now,
            ExpiresAt = now.AddDays(Math.Clamp(
                configuration.GetValue("Jwt:RefreshTokenDays", 30), 1, 90)),
            UserAgent = http.Request.Headers.UserAgent.ToString() is { Length: > 0 } agent
                ? agent[..Math.Min(agent.Length, 300)]
                : null
        });
        await db.SaveChangesAsync(cancellationToken);
        var accessToken = jwt.Create(user);
        return new AuthResultDto(
            accessToken,
            user.ToDto(),
            refreshToken,
            now.Add(jwt.AccessTokenLifetime));
    }

    public async Task<AuthResultDto?> RotateAsync(
        string refreshToken,
        HttpContext http,
        TapMoodDbContext db,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var session = await db.RefreshSessions
            .Include(item => item.User)
            .SingleOrDefaultAsync(item => item.TokenHash == Hash(refreshToken), cancellationToken);
        if (session?.User is null || session.ExpiresAt <= now)
            return null;
        if (session.RevokedAt is not null)
        {
            if (session.ReplacedBySessionId is not null)
            {
                var activeSessions = await db.RefreshSessions
                    .Where(item => item.UserId == session.UserId && item.RevokedAt == null)
                    .ToListAsync(cancellationToken);
                foreach (var active in activeSessions) active.RevokedAt = now;
                await db.SaveChangesAsync(cancellationToken);
            }
            return null;
        }

        session.RevokedAt = now;
        var result = await CreateAsync(session.User, http, db, cancellationToken);
        session.ReplacedBySessionId = await db.RefreshSessions
            .Where(item => item.TokenHash == Hash(result.RefreshToken!))
            .Select(item => item.Id)
            .SingleAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    public async Task RevokeAsync(
        string refreshToken,
        bool allSessions,
        TapMoodDbContext db,
        CancellationToken cancellationToken = default)
    {
        var session = await db.RefreshSessions.SingleOrDefaultAsync(
            item => item.TokenHash == Hash(refreshToken), cancellationToken);
        if (session is null) return;
        var now = DateTimeOffset.UtcNow;
        if (allSessions)
        {
            var activeSessions = await db.RefreshSessions
                .Where(item => item.UserId == session.UserId && item.RevokedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var active in activeSessions) active.RevokedAt = now;
            await db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            session.RevokedAt ??= now;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
