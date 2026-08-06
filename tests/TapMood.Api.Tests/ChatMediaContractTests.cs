using System.Text.Json;
using TapMood.Api.Contracts;

namespace TapMood.Api.Tests;

public sealed class ChatMediaContractTests
{
    [Fact]
    public void Gif_metadata_is_exposed_in_chat_media_contract()
    {
        var media = new ChatMediaDto(
            Guid.NewGuid(),
            "https://static.klipy.com/content.gif",
            "gif",
            "klipy-123.gif",
            0,
            Width: 640,
            Height: 360,
            PreviewUrl: "https://static.klipy.com/preview.gif",
            Provider: "klipy",
            ProviderMediaId: "123");

        var json = JsonSerializer.Serialize(media, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Contains("\"mediaType\":\"gif\"", json);
        Assert.Contains("\"provider\":\"klipy\"", json);
        Assert.Contains("\"providerMediaId\":\"123\"", json);
        Assert.Contains("\"previewUrl\":", json);
    }

    [Fact]
    public void Conversation_summary_exposes_last_media_type_and_caption_state()
    {
        var summary = new ConversationSummaryDto(
            Guid.NewGuid(), null, "Friends", null, "fallback",
            DateTimeOffset.UtcNow, 0, true, true, false, null,
            "video", false);

        Assert.Equal("video", summary.LastMessageMediaType);
        Assert.False(summary.LastMessageHasText);
    }
}
