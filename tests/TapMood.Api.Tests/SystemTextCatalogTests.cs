using TapMood.Api.Services;

namespace TapMood.Api.Tests;

public sealed class SystemTextCatalogTests
{
    [Theory]
    [InlineData("invite")]
    [InlineData("member_check_in")]
    [InlineData("mood_sync_complete")]
    [InlineData("check_in_reminder")]
    public void Notifications_are_localized_per_recipient_language(string type)
    {
        var vi = SystemTextCatalog.Notification(type, "vi");
        var en = SystemTextCatalog.Notification(type, "en");

        Assert.NotEqual(vi.Title, en.Title);
        Assert.NotEqual(vi.Body, en.Body);
    }
}
