using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TapMood.Api.Tests;

public sealed class AiChatEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Ai_responds_only_to_group_mentions_and_is_a_distinct_system_actor()
    {
        using var client = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "AI Caller",
                username = $"aicall{suffix}"[..12],
                email = $"ai-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        using var groupResponse = await client.PostAsJsonAsync(
            "/api/groups",
            new { name = "AI Group", description = "AI test", expectedMemberCount = 3 },
            TestContext.Current.CancellationToken);
        var group = JsonDocument.Parse(await groupResponse.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var groupId = group.RootElement.GetProperty("id").GetGuid();

        using var plain = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/chat/messages",
            new { message = "@TapMood AI nhưng đây chỉ là text thường" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, plain.StatusCode);
        using var afterPlain = await client.GetAsync(
            $"/api/groups/{groupId}/chat/messages",
            TestContext.Current.CancellationToken);
        var plainMessages = JsonDocument.Parse(await afterPlain.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(2, plainMessages.RootElement.GetArrayLength());
        Assert.Contains(
            plainMessages.RootElement.EnumerateArray(),
            item => item.GetProperty("message").GetString() == "group.created");

        using var tagged = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/chat/messages",
            new
            {
                message = "@TapMood AI đọc mood nhóm giúp mình với",
                mentions = new[]
                {
                    new
                    {
                        targetType = "system",
                        targetUserId = (Guid?)null,
                        label = "@TapMood AI",
                        start = 0,
                        length = 11
                    }
                }
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, tagged.StatusCode);
        using var afterTagged = await client.GetAsync(
            $"/api/groups/{groupId}/chat/messages",
            TestContext.Current.CancellationToken);
        var messages = JsonDocument.Parse(await afterTagged.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var aiMessage = Assert.Single(
            messages.RootElement.EnumerateArray(),
            item => item.GetProperty("isAiGenerated").GetBoolean());
        Assert.Equal("TapMood AI", aiMessage.GetProperty("senderName").GetString());
        Assert.Equal("fake-gemini", aiMessage.GetProperty("aiModel").GetString());
    }
}
