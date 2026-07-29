using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TapMood.Api.Tests;

public sealed class AuthEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Register_creates_a_session_and_rejects_duplicate_email()
    {
        using var client = factory.CreateClient();
        var request = new
        {
            displayName = "Test User",
            username = $"tester{Guid.NewGuid():N}"[..12],
            email = $"tester-{Guid.NewGuid():N}@example.test",
            password = "Correct-Horse-123!"
        };

        using var created = await client.PostAsJsonAsync(
            "/api/auth/register",
            request,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.True(created.Headers.TryGetValues("Set-Cookie", out var cookies));
        Assert.Contains(cookies, value => value.StartsWith("tapmood.jwt=", StringComparison.Ordinal));

        using var duplicate = await client.PostAsJsonAsync(
            "/api/auth/register",
            request with { username = $"other{Guid.NewGuid():N}"[..12] },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task Protected_endpoint_rejects_anonymous_requests()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(
            "/api/me",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_token_rotates_and_old_token_cannot_be_reused()
    {
        using var client = factory.CreateClient(new()
        {
            HandleCookies = false
        });
        client.DefaultRequestHeaders.Add("X-TapMood-Client", "native");
        var suffix = Guid.NewGuid().ToString("N");
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Refresh User",
                username = $"refresh{suffix}"[..12],
                email = $"refresh-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        var auth = JsonDocument.Parse(await registered.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var refreshToken = auth.RootElement.GetProperty("refreshToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(refreshToken));

        using var rotated = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new { refreshToken },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var rotatedPayload = JsonDocument.Parse(await rotated.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var replacementToken =
            rotatedPayload.RootElement.GetProperty("refreshToken").GetString();
        Assert.NotEqual(
            refreshToken,
            replacementToken);

        using var replayed = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new { refreshToken },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);

        using var compromisedFamily = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new { refreshToken = replacementToken },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, compromisedFamily.StatusCode);
    }

    [Fact]
    public async Task Development_phone_otp_is_single_use_and_creates_verified_user()
    {
        using var client = factory.CreateClient();
        var phone = $"+849{Random.Shared.Next(10000000, 99999999)}";
        using var requested = await client.PostAsJsonAsync(
            "/api/auth/phone/request-otp",
            new { phoneNumber = phone },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
        var requestedPayload = JsonDocument.Parse(
            await requested.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
        var code = requestedPayload.RootElement.GetProperty("developmentCode").GetString();
        Assert.Matches("^[0-9]{6}$", code!);

        using var verified = await client.PostAsJsonAsync(
            "/api/auth/phone/verify-otp",
            new { phoneNumber = phone, code },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);

        using var replayed = await client.PostAsJsonAsync(
            "/api/auth/phone/verify-otp",
            new { phoneNumber = phone, code },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
    }
}
