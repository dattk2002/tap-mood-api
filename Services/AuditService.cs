using System.Text.Json;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class AuditService
{
    public void Record(
        TapMoodDbContext db,
        Guid actorUserId,
        string action,
        string targetType,
        Guid? targetId = null,
        Guid? groupId = null,
        object? metadata = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            ActorUserId = actorUserId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            MetadataJson = metadata is null ? null : JsonSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow
        });
    }
}
