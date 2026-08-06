using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TapMood.Api.Data;

namespace TapMood.Api.Tests;

public sealed class PresenceEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Presence_uses_two_minute_threshold_and_hides_private_timestamp()
    {
        using var client = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Presence User",
                username = $"presence{suffix}"[..12],
                email = $"presence-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var me = await client.GetAsync(
            "/api/me",
            TestContext.Current.CancellationToken);
        using var meJson = JsonDocument.Parse(
            await me.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var userId = meJson.RootElement.GetProperty("id").GetGuid();

        using var group = await client.PostAsJsonAsync(
            "/api/groups",
            new
            {
                name = "Presence Group",
                description = "Presence contract tests",
                expectedMemberCount = 2
            },
            TestContext.Current.CancellationToken);
        using var groupJson = JsonDocument.Parse(
            await group.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var groupId = groupJson.RootElement.GetProperty("id").GetGuid();

        await SetLastActiveAt(userId, DateTimeOffset.UtcNow.AddSeconds(-90));
        using var active = await client.GetAsync(
            $"/api/groups/{groupId}/presence",
            TestContext.Current.CancellationToken);
        using var activeJson = JsonDocument.Parse(
            await active.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var activeUser = activeJson.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("userId").GetGuid() == userId);
        Assert.True(activeUser.GetProperty("isOnline").GetBoolean());
        Assert.True(activeUser.GetProperty("isVisible").GetBoolean());

        await SetLastActiveAt(userId, DateTimeOffset.UtcNow.AddSeconds(-121));
        using var offline = await client.GetAsync(
            $"/api/groups/{groupId}/presence",
            TestContext.Current.CancellationToken);
        using var offlineJson = JsonDocument.Parse(
            await offline.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var offlineUser = offlineJson.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("userId").GetGuid() == userId);
        Assert.False(offlineUser.GetProperty("isOnline").GetBoolean());

        using var hidden = await client.PutAsJsonAsync(
            "/api/me/status",
            new
            {
                note = (string?)null,
                activityStatus = "invisible",
                expiresAt = (DateTimeOffset?)null
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);

        using var privatePresence = await client.GetAsync(
            $"/api/groups/{groupId}/presence",
            TestContext.Current.CancellationToken);
        using var privateJson = JsonDocument.Parse(
            await privatePresence.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var hiddenUser = privateJson.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("userId").GetGuid() == userId);
        Assert.False(hiddenUser.GetProperty("isVisible").GetBoolean());
        Assert.False(hiddenUser.GetProperty("isOnline").GetBoolean());
        Assert.Equal(JsonValueKind.Null, hiddenUser.GetProperty("lastActiveAt").ValueKind);
    }

    private async Task SetLastActiveAt(Guid userId, DateTimeOffset value)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var user = await db.Users.SingleAsync(
            item => item.Id == userId,
            TestContext.Current.CancellationToken);
        user.LastActiveAt = value;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
