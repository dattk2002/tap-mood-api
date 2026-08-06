using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed record ChatVideoUploadCreateRequest(
    string FileName,
    string ContentType,
    long TotalBytes,
    string Fingerprint,
    string Message,
    Guid? RecipientUserId,
    Guid? ReplyToMessageId);

public sealed record ChatVideoUploadSnapshot(
    Guid Id,
    string Status,
    long TotalBytes,
    long UploadedBytes,
    int ChunkSizeBytes,
    DateTimeOffset ExpiresAt,
    Guid? JobId);

public sealed class ChatVideoUploadException(
    string code,
    string message,
    int statusCode = StatusCodes.Status400BadRequest) : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}

public sealed class ChatVideoUploadService(
    TapMoodDbContext db,
    ChatMediaJobQueue jobs,
    IConfiguration configuration)
{
    private const int DefaultChunkSizeBytes = 8 * 1024 * 1024;
    private const long MaxActiveBytesPerUser = 500L * 1024 * 1024;
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> SessionLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> UserQuotaLocks = new();

    public string StorageRoot
    {
        get
        {
            var root = Path.Combine(jobs.StorageRoot, "uploads");
            Directory.CreateDirectory(root);
            return root;
        }
    }

    public async Task<ChatVideoUploadSnapshot> CreateAsync(
        Guid groupId,
        Guid userId,
        ChatVideoUploadCreateRequest request,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(request.FileName).Trim();
        var contentType = request.ContentType.Trim();
        var fingerprint = request.Fingerprint.Trim();
        var message = request.Message.Trim();
        if (fileName.Length is < 1 or > 240 ||
            contentType.Length is < 1 or > 100 ||
            fingerprint.Length is < 1 or > 128)
            throw new ChatVideoUploadException(
                "upload_metadata_invalid",
                "Thông tin video upload không hợp lệ.");
        if (!ChatMediaPolicy.IsVideoContentType(contentType))
            throw new ChatVideoUploadException(
                "media_type",
                "Định dạng video không được hỗ trợ.");
        if (request.TotalBytes is <= 0 or > ChatMediaPolicy.MaxVideoBytes)
            throw new ChatVideoUploadException(
                "media_too_large",
                "Video phải nhỏ hơn 250 MB.");
        if (message.Length > 1000)
            throw new ChatVideoUploadException(
                "message_length",
                "Message can be at most 1000 characters.");

        var quotaGate = UserQuotaLocks.GetOrAdd(
            userId,
            _ => new SemaphoreSlim(1, 1));
        await quotaGate.WaitAsync(cancellationToken);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var active = await db.ChatVideoUploadSessions
                .Where(item =>
                    item.UserId == userId &&
                    item.ExpiresAt > now &&
                    (item.Status == "active" || item.Status == "paused"))
                .ToListAsync(cancellationToken);
            if (active.Count >= 2 ||
                active.Sum(item => item.TotalBytes) + request.TotalBytes >
                MaxActiveBytesPerUser)
                throw new ChatVideoUploadException(
                    "upload_quota",
                    "Bạn đã đạt giới hạn video đang upload.",
                    StatusCodes.Status429TooManyRequests);

            var id = Guid.NewGuid();
            var path = Path.Combine(StorageRoot, $"{id:N}.upload");
            await using (File.Create(path))
            {
            }
            var session = new ChatVideoUploadSession
            {
                Id = id,
                GroupId = groupId,
                UserId = userId,
                RecipientUserId = request.RecipientUserId,
                ReplyToMessageId = request.ReplyToMessageId,
                Message = message,
                FileName = fileName,
                ContentType = contentType,
                Fingerprint = fingerprint,
                Path = path,
                Status = "active",
                TotalBytes = request.TotalBytes,
                UploadedBytes = 0,
                ChunkSizeBytes = Math.Clamp(
                    configuration.GetValue("Media:VideoUploadChunkMb", 8),
                    5,
                    10) * 1024 * 1024,
                CreatedAt = now,
                UpdatedAt = now,
                ExpiresAt = now.AddHours(24)
            };
            db.ChatVideoUploadSessions.Add(session);
            await db.SaveChangesAsync(cancellationToken);
            return ToSnapshot(session);
        }
        finally
        {
            quotaGate.Release();
        }
    }

    public async Task<ChatVideoUploadSnapshot?> GetAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var session = await db.ChatVideoUploadSessions.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == id && item.UserId == userId,
                cancellationToken);
        if (session is null) return null;
        var snapshot = ToSnapshot(session);
        if (session.Status == "enqueued" && session.JobId is { } jobId)
        {
            var jobStatus = await db.ChatMediaJobs.AsNoTracking()
                .Where(item => item.Id == jobId)
                .Select(item => item.Status)
                .SingleOrDefaultAsync(cancellationToken);
            if (jobStatus is "failed" or "cancelled")
                snapshot = snapshot with { Status = jobStatus };
        }
        return snapshot;
    }

    public async Task<ChatVideoUploadSnapshot> AppendAsync(
        Guid id,
        Guid userId,
        long offset,
        string chunkSha256,
        Stream input,
        long contentLength,
        CancellationToken cancellationToken)
    {
        if (contentLength is <= 0 or > 10L * 1024 * 1024)
            throw new ChatVideoUploadException(
                "chunk_size",
                "Chunk video phải từ 1 byte đến 10 MB.");
        if (chunkSha256.Length != 64)
            throw new ChatVideoUploadException(
                "chunk_hash",
                "Thiếu SHA-256 hợp lệ cho chunk.");

        var gate = SessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var session = await db.ChatVideoUploadSessions
                .SingleOrDefaultAsync(
                    item => item.Id == id && item.UserId == userId,
                    cancellationToken) ??
                throw new ChatVideoUploadException(
                    "upload_not_found",
                    "Không tìm thấy upload session.",
                    StatusCodes.Status404NotFound);
            if (session.Status is not ("active" or "paused"))
                throw new ChatVideoUploadException(
                    "upload_state",
                    "Upload session không còn nhận chunk.",
                    StatusCodes.Status409Conflict);
            if (session.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new ChatVideoUploadException(
                    "upload_expired",
                    "Upload session đã hết hạn.",
                    StatusCodes.Status410Gone);
            var physicalBytes = File.Exists(session.Path)
                ? new FileInfo(session.Path).Length
                : 0;
            if (physicalBytes != session.UploadedBytes)
            {
                if (physicalBytes > session.TotalBytes)
                    throw new ChatVideoUploadException(
                        "upload_corrupt",
                        "Dữ liệu upload trên máy chủ không hợp lệ.",
                        StatusCodes.Status409Conflict);
                session.UploadedBytes = physicalBytes;
                session.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
            }
            if (offset != session.UploadedBytes)
                throw new ChatVideoUploadException(
                    "upload_offset",
                    $"Offset hiện tại là {session.UploadedBytes}.",
                    StatusCodes.Status409Conflict);
            if (contentLength > session.ChunkSizeBytes ||
                offset + contentLength > session.TotalBytes)
                throw new ChatVideoUploadException(
                    "chunk_range",
                    "Chunk nằm ngoài phạm vi video.");

            var chunkPath = $"{session.Path}.{Guid.NewGuid():N}.chunk";
            try
            {
                long written = 0;
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var chunk = new FileStream(
                    chunkPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    1024 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var buffer = new byte[1024 * 1024];
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        written += read;
                        if (written > contentLength)
                            throw new ChatVideoUploadException(
                                "chunk_length",
                                "Chunk lớn hơn Content-Length.");
                        hasher.AppendData(buffer, 0, read);
                        await chunk.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                }
                if (written != contentLength)
                    throw new ChatVideoUploadException(
                        "chunk_length",
                        "Chunk không khớp Content-Length.");
                var actualHash = Convert.ToHexString(hasher.GetHashAndReset());
                if (!actualHash.Equals(chunkSha256, StringComparison.OrdinalIgnoreCase))
                    throw new ChatVideoUploadException(
                        "chunk_hash",
                        "SHA-256 của chunk không khớp.");

                await using (var destination = new FileStream(
                    session.Path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.None,
                    1024 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var source = File.OpenRead(chunkPath))
                    await source.CopyToAsync(destination, cancellationToken);

                session.UploadedBytes += written;
                session.Status = "active";
                session.UpdatedAt = DateTimeOffset.UtcNow;
                session.ExpiresAt = session.UpdatedAt.AddHours(24);
                await db.SaveChangesAsync(cancellationToken);
                return ToSnapshot(session);
            }
            finally
            {
                TryDelete(chunkPath);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ChatVideoUploadSnapshot> PauseAsync(
        Guid id,
        Guid userId,
        bool paused,
        CancellationToken cancellationToken)
    {
        var gate = SessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var session = await RequireActiveAsync(id, userId, cancellationToken);
            session.Status = paused ? "paused" : "active";
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return ToSnapshot(session);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ChatVideoUploadSnapshot> CompleteAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var gate = SessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var session = await db.ChatVideoUploadSessions
                .SingleOrDefaultAsync(
                    item => item.Id == id && item.UserId == userId,
                    cancellationToken) ??
                throw new ChatVideoUploadException(
                    "upload_not_found",
                    "Không tìm thấy upload session.",
                    StatusCodes.Status404NotFound);
            if (session.Status == "enqueued" && session.JobId is not null)
                return ToSnapshot(session);
            if (session.Status is not ("active" or "paused"))
                throw new ChatVideoUploadException(
                    "upload_state",
                    "Upload session không ở trạng thái hoạt động.",
                    StatusCodes.Status409Conflict);
            if (session.UploadedBytes != session.TotalBytes)
                throw new ChatVideoUploadException(
                    "upload_incomplete",
                    "Video chưa upload hoàn tất.",
                    StatusCodes.Status409Conflict);
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;
            var jobId = Guid.NewGuid();
            var enqueued = await jobs.EnqueueAsync(
                new ChatMediaJobRequest(
                    jobId,
                    session.GroupId,
                    session.UserId,
                    session.RecipientUserId,
                    session.ReplyToMessageId,
                    session.Message,
                    [
                        new QueuedMediaFile(
                            session.Path,
                            session.FileName,
                            session.ContentType,
                            session.TotalBytes)
                    ]),
                db,
                cancellationToken);
            if (!enqueued)
                throw new ChatVideoUploadException(
                    "media_queue_full",
                    "Hàng đợi xử lý video đang đầy.",
                    StatusCodes.Status429TooManyRequests);
            session.Status = "enqueued";
            session.JobId = jobId;
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            return ToSnapshot(session);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task CancelAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var gate = SessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var session = await db.ChatVideoUploadSessions
                .SingleOrDefaultAsync(
                    item => item.Id == id && item.UserId == userId,
                    cancellationToken) ??
                throw new ChatVideoUploadException(
                    "upload_not_found",
                    "Không tìm thấy upload session.",
                    StatusCodes.Status404NotFound);
            if (session.Status == "enqueued" && session.JobId is { } jobId)
                await jobs.CancelAsync(jobId, userId, cancellationToken);
            else
                TryDelete(session.Path);
            session.Status = "cancelled";
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ChatVideoUploadSession> RequireActiveAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var session = await db.ChatVideoUploadSessions
            .SingleOrDefaultAsync(
                item => item.Id == id && item.UserId == userId,
                cancellationToken) ??
            throw new ChatVideoUploadException(
                "upload_not_found",
                "Không tìm thấy upload session.",
                StatusCodes.Status404NotFound);
        if (session.Status is not ("active" or "paused"))
            throw new ChatVideoUploadException(
                "upload_state",
                "Upload session không ở trạng thái hoạt động.",
                StatusCodes.Status409Conflict);
        return session;
    }

    private static ChatVideoUploadSnapshot ToSnapshot(ChatVideoUploadSession session) =>
        new(
            session.Id,
            session.Status,
            session.TotalBytes,
            session.UploadedBytes,
            session.ChunkSizeBytes == 0 ? DefaultChunkSizeBytes : session.ChunkSizeBytes,
            session.ExpiresAt,
            session.JobId);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
        }
    }
}
