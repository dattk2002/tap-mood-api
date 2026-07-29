using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TapMood.Api.Data;
using TapMood.Api.Services;

namespace TapMood.Api.Tests;

public sealed class TapMoodApiFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"tapmood-tests-{Guid.NewGuid()}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.UseSetting("Otp:Provider", "development");
        builder.UseSetting("Jwt:AccessTokenMinutes", "15");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TapMoodDbContext>();
            services.RemoveAll<DbContextOptions<TapMoodDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<TapMoodDbContext>>();
            services.RemoveAll<IGoogleIdTokenVerifier>();
            services.RemoveAll<IAiChatAssistant>();
            services.AddDbContext<TapMoodDbContext>(options =>
                options.UseInMemoryDatabase(_databaseName));
            services.AddSingleton<IGoogleIdTokenVerifier, FakeGoogleIdTokenVerifier>();
            services.AddSingleton<IAiChatAssistant, FakeAiChatAssistant>();
        });
    }
}

internal sealed class FakeAiChatAssistant : IAiChatAssistant
{
    public bool IsConfigured => true;

    public Task<AiGenerationResult?> GenerateAsync(
        AiChatContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<AiGenerationResult?>(new(
            context.Language == "VI"
                ? "Mood hôm nay hơi loạn nhẹ, cả nhóm thử nghỉ màn hình 5 phút nha 😌"
                : "The mood is a little chaotic—try a five-minute screen break 😌",
            "fake-gemini",
            "fake-request"));
    }
}

internal sealed class FakeGoogleIdTokenVerifier : IGoogleIdTokenVerifier
{
    public bool IsConfigured => true;

    public Task<GoogleIdentity?> VerifyAsync(
        string idToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var identity = idToken switch
        {
            "valid-google-token-authoritative" => new GoogleIdentity(
                "google-subject-1",
                "google-user@gmail.com",
                "Google User",
                "https://example.test/avatar.webp",
                "vi-VN",
                true),
            "valid-google-token-external" => new GoogleIdentity(
                "google-subject-2",
                "external@example.test",
                "External User",
                null,
                "en",
                false),
            _ => null
        };
        return Task.FromResult(identity);
    }
}
