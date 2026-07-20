using System.Net.Http.Headers;
using System.Text.Json;

namespace TapMood.Api.Services;

public sealed class CloudinaryAvatarService(HttpClient http, IConfiguration configuration)
{
    public sealed record ChatUpload(string Url, string PublicId, string MediaType, long SizeBytes, double? Duration);
    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["Cloudinary:CloudName"]) &&
        !string.IsNullOrWhiteSpace(configuration["Cloudinary:ApiKey"]) &&
        !string.IsNullOrWhiteSpace(configuration["Cloudinary:ApiSecret"]);

    public async Task<string> UploadAsync(IFormFile file, Guid userId, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("cloudinary_not_configured");
        var cloudName = configuration["Cloudinary:CloudName"]!;
        var credentials = $"{configuration["Cloudinary:ApiKey"]}:{configuration["Cloudinary:ApiSecret"]}";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.cloudinary.com/v1_1/{cloudName}/image/upload");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(credentials)));
        using var form = new MultipartFormDataContent();
        await using var source = file.OpenReadStream();
        using var content = new StreamContent(source);
        content.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
        form.Add(content, "file", file.FileName);
        form.Add(new StringContent($"tapmood/avatars/{userId}"), "public_id");
        form.Add(new StringContent("fill"), "crop");
        form.Add(new StringContent("512"), "width");
        form.Add(new StringContent("512"), "height");
        request.Content = form;
        using var response = await http.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("cloudinary_upload_failed");
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("secure_url").GetString() ?? throw new InvalidOperationException("cloudinary_missing_url");
    }

    public async Task<ChatUpload> UploadChatAsync(IFormFile file, Guid groupId, Guid userId, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("cloudinary_not_configured");
        var kind = file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "video" : "image";
        var cloudName = configuration["Cloudinary:CloudName"]!;
        var credentials = $"{configuration["Cloudinary:ApiKey"]}:{configuration["Cloudinary:ApiSecret"]}";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.cloudinary.com/v1_1/{cloudName}/{kind}/upload");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(credentials)));
        using var form = new MultipartFormDataContent();
        await using var source = file.OpenReadStream();
        using var content = new StreamContent(source);
        content.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
        form.Add(content, "file", file.FileName);
        form.Add(new StringContent($"tapmood/chat/{groupId}/{userId}/{Guid.NewGuid()}"), "public_id");
        request.Content = form;
        using var response = await http.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("cloudinary_upload_failed");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var duration = root.TryGetProperty("duration", out var durationElement) ? durationElement.GetDouble() : (double?)null;
        return new ChatUpload(root.GetProperty("secure_url").GetString()!, root.GetProperty("public_id").GetString()!, kind, file.Length, duration);
    }
}
