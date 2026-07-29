using Google.Apis.Auth;

namespace TapMood.Api.Services;

public sealed record GoogleIdentity(
    string Subject,
    string Email,
    string DisplayName,
    string? PictureUrl,
    string? Locale,
    bool IsAuthoritativeEmail);

public interface IGoogleIdTokenVerifier
{
    bool IsConfigured { get; }
    Task<GoogleIdentity?> VerifyAsync(
        string idToken,
        CancellationToken cancellationToken = default);
}

public sealed class GoogleIdTokenVerifier(
    IConfiguration configuration,
    ILogger<GoogleIdTokenVerifier> logger) : IGoogleIdTokenVerifier
{
    private readonly IReadOnlyCollection<string> _audiences =
        ReadAudiences(configuration);

    public bool IsConfigured => _audiences.Count > 0;

    public async Task<GoogleIdentity?> VerifyAsync(
        string idToken,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(idToken)) return null;

        try
        {
            var payload = await GoogleJsonWebSignature.ValidateAsync(
                idToken,
                new GoogleJsonWebSignature.ValidationSettings
                {
                    Audience = _audiences
                });
            cancellationToken.ThrowIfCancellationRequested();

            var email = payload.Email?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(payload.Subject) ||
                string.IsNullOrWhiteSpace(email) ||
                payload.EmailVerified != true)
            {
                logger.LogWarning(
                    "Google token was valid but lacked a verified email or subject.");
                return null;
            }

            var displayName = string.IsNullOrWhiteSpace(payload.Name)
                ? email.Split('@')[0]
                : payload.Name.Trim();
            var authoritative =
                email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(payload.HostedDomain);

            return new GoogleIdentity(
                payload.Subject,
                email,
                displayName,
                payload.Picture,
                payload.Locale,
                authoritative);
        }
        catch (InvalidJwtException exception)
        {
            logger.LogInformation(
                exception,
                "Rejected an invalid Google ID token.");
            return null;
        }
    }

    private static IReadOnlyCollection<string> ReadAudiences(
        IConfiguration configuration)
    {
        var configured = string.Join(
            ';',
            configuration["Google:ClientId"],
            configuration["Google:ClientIds"]);
        return configured
            .Split(';', StringSplitOptions.RemoveEmptyEntries |
                        StringSplitOptions.TrimEntries)
            .Where(value =>
                !value.StartsWith("example-", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}
