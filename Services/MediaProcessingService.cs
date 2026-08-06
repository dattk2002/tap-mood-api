using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace TapMood.Api.Services;

public enum MediaPurpose
{
    Avatar,
    RoleIcon,
    ChatImage,
    ChatVideo,
    ChatAudio,
    ChatDocument,
    CheckInVideo
}

public sealed record ProcessedMedia(
    string Path,
    string ContentType,
    string Extension,
    long SizeBytes,
    int? Width,
    int? Height,
    long? DurationMs) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        try { File.Delete(Path); } catch { }
        return ValueTask.CompletedTask;
    }
}

public sealed class MediaProcessingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class MediaProcessingService(IConfiguration configuration, ILogger<MediaProcessingService> logger)
{
    private readonly string _ffmpeg = configuration["Media:FfmpegPath"] ?? "ffmpeg";
    private readonly string _ffprobe = configuration["Media:FfprobePath"] ?? "ffprobe";
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "tapmood-media");

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunProcessAsync(_ffmpeg, ["-version"], cancellationToken);
            await RunProcessAsync(_ffprobe, ["-version"], cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ProcessedMedia> ProcessAsync(
        IFormFile file,
        MediaPurpose purpose,
        CancellationToken cancellationToken,
        long? trimStartMs = null)
    {
        ValidateInput(file, purpose);
        Directory.CreateDirectory(_tempRoot);
        var id = Guid.NewGuid().ToString("N");
        if (purpose == MediaPurpose.ChatDocument)
        {
            var documentPath = Path.Combine(_tempRoot, $"{id}-document{SafeDocumentExtension(file.FileName)}");
            await using var destination = File.Create(documentPath);
            await file.CopyToAsync(destination, cancellationToken);
            return new ProcessedMedia(documentPath, file.ContentType, Path.GetExtension(documentPath), file.Length, null, null, null);
        }
        var input = Path.Combine(_tempRoot, $"{id}-input{SafeExtension(file.FileName)}");
        var audio = purpose == MediaPurpose.ChatAudio;
        var video = purpose is MediaPurpose.ChatVideo or MediaPurpose.CheckInVideo ||
            file.ContentType.Equals("image/gif", StringComparison.OrdinalIgnoreCase);
        var output = Path.Combine(_tempRoot, $"{id}-optimized.{(audio ? "m4a" : video ? "mp4" : "webp")}");

        try
        {
            await using (var destination = File.Create(input))
                await file.CopyToAsync(destination, cancellationToken);

            var sourceInfo = await ProbeAsync(input, cancellationToken);
            ValidateMetadata(sourceInfo, purpose, trimStartMs);
            await RunFfmpegAsync(input, output, purpose, video, cancellationToken, trimStartMs);
            var outputInfo = await ProbeAsync(output, cancellationToken);
            var length = new FileInfo(output).Length;
            File.Delete(input);
            return new ProcessedMedia(
                output,
                audio ? "audio/mp4" : video ? "video/mp4" : "image/webp",
                audio ? "m4a" : video ? "mp4" : "webp",
                length,
                outputInfo.Width,
                outputInfo.Height,
                outputInfo.DurationMs);
        }
        catch (OperationCanceledException)
        {
            TryDelete(input);
            TryDelete(output);
            throw;
        }
        catch (MediaProcessingException)
        {
            TryDelete(input);
            TryDelete(output);
            throw;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Media processing failed for {Purpose}.", purpose);
            TryDelete(input);
            TryDelete(output);
            throw new MediaProcessingException("media_processing_failed", "Không thể tối ưu media. Hãy chọn hoặc quay lại file khác.");
        }
    }

    private static void ValidateInput(IFormFile file, MediaPurpose purpose)
    {
        if (file.Length <= 0) throw new MediaProcessingException("media_empty", "File media trống.");
        var maxBytes = purpose switch
        {
            MediaPurpose.RoleIcon => 256L * 1024,
            MediaPurpose.Avatar => 10L * 1024 * 1024,
            MediaPurpose.ChatImage => 15L * 1024 * 1024,
            MediaPurpose.ChatVideo when ChatMediaPolicy.IsVideoContentType(file.ContentType) =>
                ChatMediaPolicy.MaxVideoBytes,
            MediaPurpose.ChatVideo => ChatMediaPolicy.MaxGifBytes,
            MediaPurpose.ChatAudio => 25L * 1024 * 1024,
            MediaPurpose.ChatDocument => 25L * 1024 * 1024,
            MediaPurpose.CheckInVideo => 50L * 1024 * 1024,
            _ => 10L * 1024 * 1024
        };
        if (file.Length > maxBytes)
            throw new MediaProcessingException("media_too_large", $"Media vượt giới hạn {maxBytes / 1024 / 1024} MB.");

        var allowed = purpose switch
        {
            MediaPurpose.RoleIcon => new[] { "image/png", "image/webp" },
            MediaPurpose.Avatar => new[] { "image/jpeg", "image/png", "image/webp", "image/heic", "image/heif" },
            MediaPurpose.ChatImage => new[] { "image/jpeg", "image/png", "image/webp", "image/heic", "image/heif", "image/gif" },
            MediaPurpose.ChatVideo => new[] { "video/mp4", "video/quicktime", "video/webm", "image/gif" },
            MediaPurpose.ChatAudio => new[] { "audio/mp4", "audio/m4a", "audio/aac", "audio/webm", "audio/ogg", "audio/mpeg", "audio/wav", "audio/x-wav" },
            MediaPurpose.ChatDocument => new[] {
                "application/pdf", "application/msword",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                "application/vnd.ms-excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "application/vnd.ms-powerpoint", "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                "text/plain", "application/zip", "application/x-zip-compressed"
            },
            _ => new[] { "video/mp4", "video/quicktime", "video/webm" }
        };
        if (!allowed.Contains(file.ContentType, StringComparer.OrdinalIgnoreCase))
            throw new MediaProcessingException("media_type", "Định dạng media không được hỗ trợ.");
    }

    private static void ValidateMetadata(
        MediaInfo info,
        MediaPurpose purpose,
        long? trimStartMs)
    {
        if (purpose == MediaPurpose.ChatAudio && (info.DurationMs is null || info.DurationMs > 300_000))
            throw new MediaProcessingException("audio_duration", "Voice message dài tối đa 5 phút.");
        if (purpose == MediaPurpose.ChatVideo && info.DurationMs is > ChatMediaPolicy.MaxVideoDurationMs)
            throw new MediaProcessingException("video_duration", "Video chat dài tối đa 5 phút.");
        if (purpose == MediaPurpose.CheckInVideo)
        {
            if (info.DurationMs is null || info.DurationMs < 2_800)
                throw new MediaProcessingException("video_duration", "Video phải dài tối thiểu 3 giây.");
            var start = trimStartMs ?? 0;
            if (start < 0 || start + 2_800 > info.DurationMs)
                throw new MediaProcessingException("video_trim_range", "Đoạn 3 giây đã chọn nằm ngoài video.");
            if (trimStartMs is null && info.DurationMs > 3_200)
                throw new MediaProcessingException("video_duration", "Hãy chọn một đoạn 3 giây trong video.");
        }
    }

    private async Task RunFfmpegAsync(
        string input,
        string output,
        MediaPurpose purpose,
        bool video,
        CancellationToken cancellationToken,
        long? trimStartMs)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
        if (purpose == MediaPurpose.CheckInVideo && trimStartMs.HasValue)
            args.AddRange(["-ss", (trimStartMs.Value / 1000d).ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", input]);
        if (purpose == MediaPurpose.ChatAudio)
        {
            args.AddRange(["-vn", "-c:a", "aac", "-b:a", "96k", "-ar", "44100", "-ac", "1", "-map_metadata", "-1"]);
        }
        else if (!video)
        {
            var filter = purpose switch
            {
                MediaPurpose.RoleIcon => "scale=128:128:force_original_aspect_ratio=decrease,format=rgba,pad=128:128:(ow-iw)/2:(oh-ih)/2:color=0x00000000",
                MediaPurpose.Avatar => "scale=1024:1024:force_original_aspect_ratio=increase,crop=1024:1024,setsar=1",
                _ => "scale=1920:1920:force_original_aspect_ratio=decrease:force_divisible_by=2"
            };
            args.AddRange(["-vf", filter, "-frames:v", "1", "-c:v", "libwebp",
                "-quality", purpose == MediaPurpose.Avatar ? "82" : "80", "-map_metadata", "-1"]);
        }
        else
        {
            var checkIn = purpose == MediaPurpose.CheckInVideo;
            var filter = checkIn
                ? "scale=1280:720:force_original_aspect_ratio=increase,crop=1280:720,fps=30,setsar=1"
                : "scale=1280:720:force_original_aspect_ratio=decrease:force_divisible_by=2,fps=30,setsar=1";
            args.AddRange(["-vf", filter, "-c:v", "libx264", "-preset", checkIn ? "medium" : "fast",
                "-pix_fmt", "yuv420p", "-b:v", checkIn ? "1200k" : "1100k",
                "-maxrate", checkIn ? "1400k" : "1300k", "-bufsize", checkIn ? "3000k" : "2200k",
                "-movflags", "+faststart", "-map_metadata", "-1"]);
            if (checkIn || purpose == MediaPurpose.ChatVideo)
                args.AddRange(checkIn ? ["-an"] : ["-c:a", "aac", "-b:a", "96k"]);
            if (checkIn && trimStartMs.HasValue)
                args.AddRange(["-t", "3"]);
        }
        args.Add(output);
        await RunProcessAsync(_ffmpeg, args, cancellationToken);
    }

    private async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        var output = await RunProcessAsync(_ffprobe,
            ["-v", "error", "-show_entries",
                "stream=width,height:format=duration", "-of", "json", path],
            cancellationToken);
        using var json = JsonDocument.Parse(output);
        var streams = json.RootElement.GetProperty("streams");
        var format = json.RootElement.GetProperty("format");
        long? duration = null;
        if (format.TryGetProperty("duration", out var durationElement) &&
            double.TryParse(durationElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            duration = (long)Math.Round(seconds * 1000);
        int? width = null, height = null;
        foreach (var stream in streams.EnumerateArray())
            if (stream.TryGetProperty("width", out var widthValue))
            {
                width = widthValue.GetInt32();
                height = stream.GetProperty("height").GetInt32();
                break;
            }
        return new MediaInfo(width, height, duration);
    }

    private static async Task<string> RunProcessAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ??
            throw new MediaProcessingException("media_processor_missing", "Không thể khởi chạy FFmpeg.");
        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch { }
        });
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(cancellationToken);
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
            throw new MediaProcessingException("invalid_media", string.IsNullOrWhiteSpace(error)
                ? "Media không hợp lệ."
                : "Media không hợp lệ hoặc không thể giải mã.");
        return output;
    }

    private static string SafeExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".heic" or ".heif"
            or ".mp4" or ".mov" or ".webm" ? extension : ".bin";
    }

    private static string SafeDocumentExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension is ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".zip"
            ? extension : ".bin";
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private sealed record MediaInfo(int? Width, int? Height, long? DurationMs);
}
