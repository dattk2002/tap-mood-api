namespace TapMood.Api.Services;

public static class ChatMediaPolicy
{
    public const long MaxVideoBytes = 250L * 1024 * 1024;
    public const long MaxGifBytes = 50L * 1024 * 1024;
    public const long MaxRequestBytes = 300L * 1024 * 1024;
    public const long MaxVideoDurationMs = 300_500;

    public static bool IsVideoContentType(string contentType) =>
        contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
}
