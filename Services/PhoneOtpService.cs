using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed record OtpDispatchResult(bool Sent, string? DevelopmentCode, string? Error);

public sealed class PhoneOtpService(
    IConfiguration configuration,
    IHttpClientFactory httpClientFactory,
    IWebHostEnvironment environment,
    ILogger<PhoneOtpService> logger)
{
    public async Task<(PhoneOtpChallenge Challenge, OtpDispatchResult Dispatch)> RequestAsync(
        string phoneNumber, TapMoodDbContext db, CancellationToken cancellationToken)
    {
        var recent = await db.PhoneOtpChallenges.CountAsync(
            item => item.PhoneNumber == phoneNumber &&
                    item.CreatedAt > DateTimeOffset.UtcNow.AddMinutes(-10),
            cancellationToken);
        if (recent >= 3)
            return (new PhoneOtpChallenge(), new(false, null, "otp_rate_limited"));

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var challenge = new PhoneOtpChallenge
        {
            Id = Guid.NewGuid(),
            PhoneNumber = phoneNumber,
            CodeHash = AuthSessionService.Hash(code),
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        };
        db.PhoneOtpChallenges.Add(challenge);
        await db.SaveChangesAsync(cancellationToken);
        var dispatch = await SendAsync(phoneNumber, code, cancellationToken);
        return (challenge, dispatch);
    }

    public async Task<bool> VerifyAsync(
        string phoneNumber, string code, TapMoodDbContext db, CancellationToken cancellationToken)
    {
        var challenge = await db.PhoneOtpChallenges
            .Where(item => item.PhoneNumber == phoneNumber && item.ConsumedAt == null)
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (challenge is null || challenge.ExpiresAt <= DateTimeOffset.UtcNow ||
            challenge.FailedAttempts >= 5) return false;
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(challenge.CodeHash),
                Convert.FromHexString(AuthSessionService.Hash(code))))
        {
            challenge.FailedAttempts++;
            await db.SaveChangesAsync(cancellationToken);
            return false;
        }
        challenge.ConsumedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<OtpDispatchResult> SendAsync(
        string phoneNumber, string code, CancellationToken cancellationToken)
    {
        var provider = configuration["Otp:Provider"]?.Trim().ToLowerInvariant() ?? "disabled";
        if (provider == "development" && (environment.IsDevelopment() || environment.IsEnvironment("Test")))
        {
            logger.LogInformation("Development OTP for {PhoneNumber}: {Code}", phoneNumber, code);
            return new(true, code, null);
        }
        if (provider != "twilio") return new(false, null, "otp_not_configured");
        var sid = configuration["Twilio:AccountSid"];
        var token = configuration["Twilio:AuthToken"];
        var from = configuration["Twilio:FromNumber"];
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(from))
            return new(false, null, "otp_not_configured");
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"https://api.twilio.com/2010-04-01/Accounts/{sid}/Messages.json");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($"{sid}:{token}")));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["To"] = phoneNumber, ["From"] = from, ["Body"] = $"TapMood code: {code}. Expires in 5 minutes."
        });
        using var response = await httpClientFactory.CreateClient().SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode
            ? new(true, null, null)
            : new(false, null, "otp_delivery_failed");
    }
}
