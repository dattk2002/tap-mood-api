using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Contracts;
using TapMood.Api.Data;
using TapMood.Api.Hubs;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed record QueuedMediaFile(string Path, string FileName, string ContentType, long Length);
public sealed record ChatMediaJobRequest(
    Guid Id,
    Guid GroupId,
    Guid UserId,
    Guid? RecipientUserId,
    Guid? ReplyToMessageId,
    string Message,
    IReadOnlyList<QueuedMediaFile> Files);
public sealed record ChatMediaJobSnapshot(
    Guid Id,
    string Status,
    string Stage,
    ChatMessageDto? Result,
    string? Error);
public sealed record ChatMediaJobProgressDto(
    Guid JobId,
    string Status,
    string Stage,
    string? Error = null);

public sealed class ChatMediaJobQueue(
    IServiceScopeFactory scopeFactory,
    IHubContext<TapMoodRealtimeHub> realtime,
    IConfiguration configuration,
    ILogger<ChatMediaJobQueue> logger) : BackgroundService
{
    private readonly string _workerId = $"{Environment.MachineName}-{Guid.NewGuid():N}";
    private readonly SemaphoreSlim _workSignal = new(0, 1);
    private TimeSpan LeaseDuration => TimeSpan.FromMinutes(Math.Clamp(
        configuration.GetValue("Media:JobLeaseMinutes", 15),
        5,
        60));
    private TimeSpan LeaseHeartbeatInterval => TimeSpan.FromSeconds(Math.Clamp(
        configuration.GetValue("Media:JobLeaseHeartbeatSeconds", 60),
        15,
        300));

    public string StorageRoot
    {
        get
        {
            var configured = configuration["Media:JobStoragePath"];
            var root = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Path.GetTempPath(), "tapmood-media-jobs")
                : Path.GetFullPath(configured);
            Directory.CreateDirectory(root);
            return root;
        }
    }

    public async Task<bool> EnqueueAsync(
        ChatMediaJobRequest request,
        TapMoodDbContext db,
        CancellationToken cancellationToken = default)
    {
        var maxQueued = Math.Clamp(configuration.GetValue("Media:MaxQueuedJobs", 100), 10, 1000);
        if (await db.ChatMediaJobs.CountAsync(
                item => item.Status == "queued" || item.Status == "processing",
                cancellationToken) >= maxQueued)
            return false;
        var now = DateTimeOffset.UtcNow;
        var entity = new ChatMediaJobEntity
        {
            Id = request.Id,
            GroupId = request.GroupId,
            UserId = request.UserId,
            RecipientUserId = request.RecipientUserId,
            ReplyToMessageId = request.ReplyToMessageId,
            Message = request.Message,
            CreatedAt = now,
            AvailableAt = now,
            UpdatedAt = now,
            Files = request.Files.Select(file => new ChatMediaJobFileEntity
            {
                Id = Guid.NewGuid(),
                JobId = request.Id,
                Path = file.Path,
                FileName = file.FileName,
                ContentType = file.ContentType,
                Length = file.Length
            }).ToList()
        };
        db.ChatMediaJobs.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        SignalWorkAvailable();
        return true;
    }

    public async Task<ChatMediaJobSnapshot?> GetAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var job = await db.ChatMediaJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id && item.UserId == userId, cancellationToken);
        if (job is null) return null;
        ChatMessageDto? result = null;
        if (job.ResultMessageId is { } messageId)
        {
            var message = await db.ChatMessages.Include(item => item.User)
                .SingleOrDefaultAsync(item => item.Id == messageId, cancellationToken);
            if (message is not null)
            {
                var media = await db.ChatMedia.Where(item => item.MessageId == messageId)
                    .ToListAsync(cancellationToken);
                result = new ChatMessageDto(
                    message.Id, message.GroupId, message.UserId, message.RecipientUserId,
                    message.User?.DisplayName ?? string.Empty, message.Message, "sent",
                    message.CreatedAt, message.ReplyToMessageId, message.IsRecalled,
                    media.Select(item => new ChatMediaDto(
                        item.Id, item.Url, item.MediaType, item.FileName, item.SizeBytes,
                        item.Status, item.Width, item.Height, item.DurationMs,
                        item.PreviewUrl, item.Provider, item.ProviderMediaId)).ToList(),
                    SenderAvatarUrl: message.User?.AvatarUrl);
            }
        }
        return new(job.Id, job.Status, job.Stage, result, job.Error);
    }

    public async Task<bool> CancelAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var job = await db.ChatMediaJobs.Include(item => item.Files)
            .SingleOrDefaultAsync(item => item.Id == id && item.UserId == userId, cancellationToken);
        if (job is null || job.Status is "completed" or "failed" or "cancelled") return false;
        job.Status = "cancelled";
        job.Stage = "cancelled";
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        DeleteInputs(job.Files);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var worked = await TryProcessNextAsync(stoppingToken);
                if (!worked)
                {
                    var fallbackSeconds = Math.Clamp(
                        configuration.GetValue("Media:JobFallbackPollSeconds", 10),
                        1,
                        300);
                    await _workSignal.WaitAsync(
                        TimeSpan.FromSeconds(fallbackSeconds),
                        stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Durable chat-media worker iteration failed.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    private void SignalWorkAvailable()
    {
        try
        {
            _workSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            // A wake-up is already pending; one signal is enough to drain the queue.
        }
    }

    private async Task<bool> TryProcessNextAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
        var now = DateTimeOffset.UtcNow;
        var candidateId = await db.ChatMediaJobs
            .Where(item =>
                item.AvailableAt <= now &&
                (item.Status == "queued" ||
                 (item.Status == "processing" && item.LeaseExpiresAt < now)))
            .OrderBy(item => item.CreatedAt)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (candidateId is null) return false;

        var claimed = await db.ChatMediaJobs
            .Where(item =>
                item.Id == candidateId &&
                (item.Status == "queued" ||
                 (item.Status == "processing" && item.LeaseExpiresAt < now)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, "processing")
                .SetProperty(item => item.Stage, "optimizing")
                .SetProperty(item => item.LeaseOwner, _workerId)
                .SetProperty(item => item.LeaseExpiresAt, now.Add(LeaseDuration))
                .SetProperty(item => item.UpdatedAt, now),
                cancellationToken);
        if (claimed == 0) return true;

        var job = await db.ChatMediaJobs.Include(item => item.Files)
            .SingleAsync(item => item.Id == candidateId, cancellationToken);
        await NotifyProgressAsync(job, cancellationToken);
        using var heartbeatCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeat = MaintainLeaseAsync(job.Id, heartbeatCancellation);
        try
        {
            var result = await ProcessAsync(
                job,
                db,
                scope.ServiceProvider,
                heartbeatCancellation.Token);
            await StopLeaseHeartbeatAsync(heartbeatCancellation, heartbeat);
            job.Status = "completed";
            job.Stage = "finalizing";
            job.ResultMessageId = result.Id;
            job.Error = null;
            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await NotifyProgressAsync(job, cancellationToken);
            DeleteInputs(job.Files);
        }
        catch (Exception error)
        {
            await StopLeaseHeartbeatAsync(heartbeatCancellation, heartbeat);
            logger.LogError(error, "Chat media job {JobId} failed.", job.Id);
            await db.Entry(job).ReloadAsync(CancellationToken.None);
            if (job.Status == "cancelled")
            {
                DeleteInputs(job.Files);
                return true;
            }
            job.Attempts++;
            var maxAttempts = Math.Clamp(configuration.GetValue("Media:JobMaxAttempts", 3), 1, 10);
            if (job.Attempts < maxAttempts)
            {
                job.Status = "queued";
                job.Stage = "queued";
                job.AvailableAt = DateTimeOffset.UtcNow.AddSeconds(Math.Pow(2, job.Attempts) * 5);
            }
            else
            {
                job.Status = "failed";
                job.Stage = "failed";
                job.Error = error is MediaProcessingException media
                    ? media.Message
                    : "Không thể xử lý media.";
                DeleteInputs(job.Files);
            }
            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            await NotifyProgressAsync(job, CancellationToken.None);
        }
        return true;
    }

    private async Task<ChatMessage> ProcessAsync(
        ChatMediaJobEntity job,
        TapMoodDbContext db,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var processor = services.GetRequiredService<MediaProcessingService>();
        var cloudinary = services.GetRequiredService<CloudinaryMediaService>();
        var uploaded = new List<(ChatMediaJobFileEntity File, CloudinaryMedia Media)>();
        try
        {
            foreach (var file in job.Files)
            {
                await db.Entry(job).ReloadAsync(cancellationToken);
                if (job.Status == "cancelled") throw new OperationCanceledException();
                await using var stream = File.OpenRead(file.Path);
                var formFile = new FormFile(stream, 0, file.Length, "files", file.FileName)
                {
                    Headers = new HeaderDictionary(),
                    ContentType = file.ContentType
                };
                var purpose = file.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                    ? MediaPurpose.ChatAudio
                    : file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                      file.ContentType == "image/gif"
                        ? MediaPurpose.ChatVideo
                        : file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                            ? MediaPurpose.ChatImage
                            : MediaPurpose.ChatDocument;
                await using var optimized = await processor.ProcessAsync(formFile, purpose, cancellationToken);
                job.Stage = "uploading";
                job.LeaseExpiresAt = DateTimeOffset.UtcNow.Add(LeaseDuration);
                await db.SaveChangesAsync(cancellationToken);
                await NotifyProgressAsync(job, cancellationToken);
                var media = await cloudinary.UploadAsync(
                    optimized,
                    $"tapmood/chat/{job.GroupId:N}/{job.UserId:N}/{Guid.NewGuid():N}",
                    true,
                    cancellationToken);
                uploaded.Add((file, media with
                {
                    Url = cloudinary.CreateDeliveryUrl(media.Url, media.PublicId, media.ResourceType)
                }));
            }

            var message = new ChatMessage
            {
                Id = Guid.NewGuid(),
                GroupId = job.GroupId,
                UserId = job.UserId,
                RecipientUserId = job.RecipientUserId,
                ReplyToMessageId = job.ReplyToMessageId,
                Message = job.Message,
                CreatedAt = DateTimeOffset.UtcNow
            };
            job.Stage = "finalizing";
            job.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await NotifyProgressAsync(job, cancellationToken);
            db.ChatMessages.Add(message);
            foreach (var item in uploaded)
                db.ChatMedia.Add(new ChatMedia
                {
                    Id = Guid.NewGuid(),
                    MessageId = message.Id,
                    Url = item.Media.Url,
                    PublicId = item.Media.PublicId,
                    MediaType = item.Media.ResourceType,
                    PreviewUrl = item.Media.ResourceType == "video"
                        ? cloudinary.CreateVideoThumbnailUrl(item.Media.PublicId)
                        : null,
                    FileName = item.File.FileName,
                    SizeBytes = item.Media.SizeBytes,
                    Status = "ready",
                    Width = item.Media.Width,
                    Height = item.Media.Height,
                    DurationMs = item.Media.DurationMs
                });
            var recipients = job.RecipientUserId is { } recipient
                ? [recipient]
                : await db.GroupMembers
                    .Where(item => item.GroupId == job.GroupId && item.UserId != job.UserId)
                    .Select(item => item.UserId)
                    .ToListAsync(cancellationToken);
            foreach (var recipientId in recipients)
                db.ChatMessageReads.Add(new ChatMessageRead
                {
                    Id = Guid.NewGuid(), MessageId = message.Id, UserId = recipientId
                });
            await db.SaveChangesAsync(cancellationToken);
            await db.Entry(message).Reference(item => item.User).LoadAsync(cancellationToken);
            var dto = message.ToDto();
            if (job.RecipientUserId is { } peer)
                await realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(peer))
                    .SendAsync("chat.message.created", dto, cancellationToken);
            else
                await realtime.Clients.Group(TapMoodRealtimeHub.GroupRoom(job.GroupId))
                    .SendAsync("chat.message.created", dto, cancellationToken);
            return message;
        }
        catch
        {
            foreach (var item in uploaded)
                await cloudinary.DeleteAsync(
                    item.Media.PublicId, item.Media.ResourceType, CancellationToken.None);
            throw;
        }
    }

    private static void DeleteInputs(IEnumerable<ChatMediaJobFileEntity> files)
    {
        foreach (var file in files)
        {
            try { File.Delete(file.Path); } catch { }
        }
    }

    private Task NotifyProgressAsync(
        ChatMediaJobEntity job,
        CancellationToken cancellationToken) =>
        realtime.Clients.Group(TapMoodRealtimeHub.UserGroup(job.UserId))
            .SendAsync(
                "chat.media.job.changed",
                new ChatMediaJobProgressDto(
                    job.Id,
                    job.Status,
                    job.Stage,
                    job.Error),
                cancellationToken);

    private async Task MaintainLeaseAsync(
        Guid jobId,
        CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(LeaseHeartbeatInterval, cancellationToken);
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TapMoodDbContext>();
                var now = DateTimeOffset.UtcNow;
                var renewed = await db.ChatMediaJobs
                    .Where(item =>
                        item.Id == jobId &&
                        item.Status == "processing" &&
                        item.LeaseOwner == _workerId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.LeaseExpiresAt, now.Add(LeaseDuration))
                        .SetProperty(item => item.UpdatedAt, now),
                        cancellationToken);
                if (renewed == 0)
                {
                    cancellation.Cancel();
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(
                    error,
                    "Unable to renew lease for chat media job {JobId}.",
                    jobId);
            }
        }
    }

    private static async Task StopLeaseHeartbeatAsync(
        CancellationTokenSource cancellation,
        Task heartbeat)
    {
        cancellation.Cancel();
        try
        {
            await heartbeat;
        }
        catch (OperationCanceledException)
        {
        }
    }
}
