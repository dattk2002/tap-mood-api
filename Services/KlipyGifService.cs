using System.Text.Json;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class KlipyGifService(HttpClient http, IConfiguration configuration, ILogger<KlipyGifService> logger)
{
    private readonly string _apiKey = FirstConfigured(
        configuration["Klipy:ApiKey"],
        configuration["KLIPY:API_KEY"]);

    private static string FirstConfigured(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
        ?.Trim() ?? string.Empty;

    public async Task RefreshExpiredAsync(
        TapMoodDbContext db,
        IReadOnlyCollection<ChatMedia> media,
        CancellationToken cancellationToken = default)
    {
        if (_apiKey.Length == 0) return;
        var threshold = DateTimeOffset.UtcNow.AddHours(-24);
        var expired = media.Where(item =>
                item.Provider == "klipy" &&
                !string.IsNullOrWhiteSpace(item.ProviderMediaId) &&
                (!item.ProviderMetadataRefreshedAt.HasValue ||
                 item.ProviderMetadataRefreshedAt.Value <= threshold))
            .ToList();
        if (expired.Count == 0) return;

        foreach (var batch in expired.Chunk(50))
        {
            var ids = string.Join(',', batch.Select(item => item.ProviderMediaId));
            var uri = new UriBuilder("https://api.klipy.com/v2/posts")
            {
                Query = string.Join('&',
                    $"key={Uri.EscapeDataString(_apiKey)}",
                    $"ids={Uri.EscapeDataString(ids)}",
                    "media_filter=gif,tinygif,preview")
            }.Uri;
            try
            {
                using var response = await http.GetAsync(uri, cancellationToken);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var payload = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var now = DateTimeOffset.UtcNow;
                foreach (var result in payload.RootElement.GetProperty("results").EnumerateArray())
                {
                    var id = result.GetProperty("id").GetString();
                    var target = batch.FirstOrDefault(item => item.ProviderMediaId == id);
                    if (target is null) continue;
                    var formats = result.GetProperty("media_formats");
                    var content = formats.TryGetProperty("gif", out var gif)
                        ? gif
                        : formats.GetProperty("tinygif");
                    var preview = formats.TryGetProperty("preview", out var still)
                        ? still
                        : content;
                    target.Url = content.GetProperty("url").GetString() ?? target.Url;
                    target.PreviewUrl = preview.GetProperty("url").GetString() ?? target.PreviewUrl;
                    target.ProviderMetadataRefreshedAt = now;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Unable to refresh KLIPY GIF metadata.");
            }
        }

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(cancellationToken);
    }
}
