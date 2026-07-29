using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TapMood.Api.Tests;

public sealed class PrivacyLifecycleTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task User_can_export_soft_delete_and_restore_account()
    {
        using var client = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        var identifier = $"privacy-{suffix}@example.test";
        var password = "Correct-Horse-123!";
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Privacy User",
                username = $"privacy{suffix}"[..12],
                email = identifier,
                password
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var exported = await client.GetAsync(
            "/api/me/export",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        var exportJson = JsonDocument.Parse(await exported.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal("tapmood-personal-data-v1",
            exportJson.RootElement.GetProperty("format").GetString());

        using var deleteRequest = new HttpRequestMessage(HttpMethod.Delete, "/api/me")
        {
            Content = JsonContent.Create(new { confirmation = "DELETE" })
        };
        using var deleted = await client.SendAsync(
            deleteRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        using var rejected = await client.GetAsync(
            "/api/me",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

        using var restored = await client.PostAsJsonAsync(
            "/api/auth/restore",
            new { identifier, password },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        using var activeAgain = await client.GetAsync(
            "/api/me",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, activeAgain.StatusCode);
    }
}
