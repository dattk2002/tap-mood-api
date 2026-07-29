using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TapMood.Api.Tests;

public sealed class GoogleAuthEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Config_reports_google_login_availability()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(
            "/api/auth/google/config",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);
        Assert.True(payload.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task Verified_google_identity_creates_and_reuses_the_same_user()
    {
        using var client = factory.CreateClient();
        var request = new { idToken = "valid-google-token-authoritative" };

        using var first = await client.PostAsJsonAsync(
            "/api/auth/google",
            request,
            TestContext.Current.CancellationToken);
        using var second = await client.PostAsJsonAsync(
            "/api/auth/google",
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var firstPayload = await first.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);
        var secondPayload = await second.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            firstPayload.GetProperty("user").GetProperty("id").GetString(),
            secondPayload.GetProperty("user").GetProperty("id").GetString());
    }

    [Fact]
    public async Task Invalid_google_token_is_rejected()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/google",
            new { idToken = "invalid-google-token-value" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
