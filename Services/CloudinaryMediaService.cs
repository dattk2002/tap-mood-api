using CloudinaryDotNet;
using CloudinaryDotNet.Actions;

namespace TapMood.Api.Services;

public sealed record CloudinaryMedia(
    string Url,
    string PublicId,
    string ResourceType,
    long SizeBytes,
    int? Width,
    int? Height,
    long? DurationMs,
    string Status = "ready");

public sealed class CloudinaryMediaService
{
    private readonly Cloudinary? _cloudinary;
    private readonly int _playbackMinutes;
    private readonly int _largeUploadChunkBytes;

    public CloudinaryMediaService(IConfiguration configuration)
    {
        var cloudName = FirstConfigured(
            configuration["Cloudinary:CloudName"],
            configuration["CLOUDINARY_CLOUD_NAME"]);
        var apiKey = FirstConfigured(
            configuration["Cloudinary:ApiKey"],
            configuration["CLOUDINARY_API_KEY"]);
        var apiSecret = FirstConfigured(
            configuration["Cloudinary:ApiSecret"],
            configuration["CLOUDINARY_API_SECRET"]);
        _playbackMinutes = int.TryParse(configuration["Cloudinary:PlaybackUrlMinutes"], out var minutes) ? minutes : 60;
        _largeUploadChunkBytes = Math.Clamp(
            configuration.GetValue("Cloudinary:LargeUploadChunkMb", 20),
            5,
            100) * 1024 * 1024;
        if (string.IsNullOrWhiteSpace(cloudName) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret))
            return;
        _cloudinary = new Cloudinary(new Account(cloudName, apiKey, apiSecret)) { Api = { Secure = true } };
    }

    public bool IsConfigured => _cloudinary is not null;

    public async Task<CloudinaryMedia> UploadAsync(
        ProcessedMedia media,
        string publicId,
        bool authenticated,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        if (media.ContentType.StartsWith("video/", StringComparison.Ordinal) ||
            media.ContentType.StartsWith("audio/", StringComparison.Ordinal))
        {
            var parameters = new VideoUploadParams
            {
                File = new FileDescription(media.Path),
                PublicId = publicId,
                Type = authenticated ? "authenticated" : "upload",
                Overwrite = true
            };
            var result = media.SizeBytes > _largeUploadChunkBytes
                ? await _cloudinary!.UploadLargeAsync(
                    parameters,
                    _largeUploadChunkBytes,
                    cancellationToken)
                : await _cloudinary!.UploadAsync(parameters, cancellationToken);
            EnsureSuccess(result.Error?.Message);
            return new CloudinaryMedia(
                result.SecureUrl?.ToString() ?? string.Empty,
                result.PublicId,
                media.ContentType.StartsWith("audio/", StringComparison.Ordinal) ? "audio" : "video",
                result.Bytes,
                result.Width,
                result.Height,
                result.Duration > 0 ? (long)Math.Round(result.Duration * 1000) : media.DurationMs);
        }

        if (!media.ContentType.StartsWith("image/", StringComparison.Ordinal))
        {
            var raw = await _cloudinary!.UploadAsync(new RawUploadParams
            {
                File = new FileDescription(media.Path),
                PublicId = publicId,
                Type = authenticated ? "authenticated" : "upload",
                Overwrite = true
            }, null, cancellationToken);
            EnsureSuccess(raw.Error?.Message);
            return new CloudinaryMedia(raw.SecureUrl?.ToString() ?? string.Empty,
                raw.PublicId, "raw", raw.Bytes, null, null, null);
        }
        var image = await _cloudinary!.UploadAsync(new ImageUploadParams
        {
            File = new FileDescription(media.Path),
            PublicId = publicId,
            Type = authenticated ? "authenticated" : "upload",
            Overwrite = true
        }, cancellationToken);
        EnsureSuccess(image.Error?.Message);
        return new CloudinaryMedia(
            image.SecureUrl?.ToString() ?? string.Empty,
            image.PublicId,
            "image",
            image.Bytes,
            image.Width,
            image.Height,
            null);
    }

    public string CreateDeliveryUrl(string storedUrl, string? publicId, string? resourceType)
    {
        if (string.IsNullOrWhiteSpace(publicId)) return IsLegacyR2Key(storedUrl) ? string.Empty : storedUrl;
        EnsureConfigured();
        return _cloudinary!.Api.UrlImgUp
            .ResourceType(resourceType is "video" or "audio" ? "video" : resourceType == "raw" ? "raw" : "image")
            .Type("authenticated")
            .Signed(true)
            .Format(resourceType == "video" ? "mp4" : resourceType == "audio" ? "m4a" : resourceType == "image" ? "webp" : null)
            .BuildUrl(publicId);
    }

    public string? CreateVideoThumbnailUrl(string? publicId)
    {
        if (string.IsNullOrWhiteSpace(publicId)) return null;
        EnsureConfigured();
        return _cloudinary!.Api.UrlImgUp
            .ResourceType("video")
            .Type("authenticated")
            .Signed(true)
            .Format("jpg")
            .Transform(new Transformation().RawTransformation("so_0,w_640,c_limit,q_auto"))
            .BuildUrl(publicId);
    }

    public async Task DeleteAsync(string? publicId, string? resourceType, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(publicId) || _cloudinary is null) return;
        cancellationToken.ThrowIfCancellationRequested();
        await _cloudinary.DestroyAsync(new DeletionParams(publicId)
        {
            ResourceType = resourceType is "video" or "audio" ? ResourceType.Video :
                resourceType == "raw" ? ResourceType.Raw : ResourceType.Image,
            Type = "authenticated",
            Invalidate = true
        });
    }

    private static bool IsLegacyR2Key(string value) =>
        value.StartsWith("pending/", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("checkins/", StringComparison.OrdinalIgnoreCase);

    private static string FirstConfigured(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
        ?.Trim() ?? string.Empty;

    private void EnsureConfigured()
    {
        if (_cloudinary is null) throw new InvalidOperationException("cloudinary_not_configured");
    }

    private static void EnsureSuccess(string? error)
    {
        if (!string.IsNullOrWhiteSpace(error)) throw new InvalidOperationException($"cloudinary_upload_failed: {error}");
    }
}
