using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public static class GroupPermissions
{
    public const string GroupUpdate = "group:update";
    public const string GroupDelete = "group:delete";
    public const string InviteCreate = "invite:create";
    public const string SettingsUpdate = "settings:update";
    public const string RolesManage = "roles:manage";
    public const string MembersManage = "members:manage";
    public const string CheckInsModerate = "checkins:moderate";
    public const string ChatModerate = "chat:moderate";
    public const string AiInvoke = "ai:invoke";

    public static readonly HashSet<string> All = new(StringComparer.OrdinalIgnoreCase)
    {
        GroupUpdate, GroupDelete, InviteCreate, SettingsUpdate, RolesManage,
        MembersManage, CheckInsModerate, ChatModerate, AiInvoke
    };
}

public sealed class GroupAuthorizationService
{
    public async Task<bool> HasPermissionAsync(
        TapMoodDbContext db,
        Guid groupId,
        Guid userId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        var group = await db.Groups.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == groupId, cancellationToken);
        if (group is null) return false;
        if (group.OwnerUserId == userId) return true;
        var separator = permission.IndexOf(':');
        var resource = permission[..separator];
        var action = permission[(separator + 1)..];
        return await db.GroupMembers
            .Where(item => item.GroupId == groupId && item.UserId == userId && item.RoleId != null)
            .SelectMany(item => db.RolePermissions.Where(permissionItem =>
                permissionItem.RoleId == item.RoleId &&
                permissionItem.Resource == resource &&
                permissionItem.Action == action))
            .AnyAsync(cancellationToken);
    }

    public async Task<Dictionary<string, GroupRole>> CreateDefaultRolesAsync(
        TapMoodDbContext db, Guid groupId, CancellationToken cancellationToken = default)
    {
        var roles = new Dictionary<string, GroupRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["Owner"] = NewRole(groupId, "Owner", "#FF7A3D", true, true, 0),
            ["Admin"] = NewRole(groupId, "Admin", "#8B5CF6", false, true, 1),
            ["Member"] = NewRole(groupId, "Member", "#64748B", false, true, 2)
        };
        db.GroupRoles.AddRange(roles.Values);
        AddPermissions(db, roles["Owner"], GroupPermissions.All);
        AddPermissions(db, roles["Admin"], GroupPermissions.All.Where(item => item != GroupPermissions.GroupDelete));
        AddPermissions(db, roles["Member"], [GroupPermissions.AiInvoke]);
        return roles;
    }

    public static string[] NormalizePermissions(IEnumerable<string> permissions)
    {
        var normalized = permissions
            .Select(item => item.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Any(item => !GroupPermissions.All.Contains(item)))
            throw new ArgumentException("One or more permissions are unsupported.");
        return normalized;
    }

    public static void ReplacePermissions(
        TapMoodDbContext db, GroupRole role, IEnumerable<string> permissions)
    {
        db.RolePermissions.RemoveRange(
            db.RolePermissions.Where(item => item.RoleId == role.Id));
        AddPermissions(db, role, permissions);
    }

    private static GroupRole NewRole(
        Guid groupId, string name, string color, bool leader, bool system, int position) =>
        new()
        {
            Id = Guid.NewGuid(), GroupId = groupId, Name = name, Color = color,
            IsLeader = leader, IsSystem = system, Position = position
        };

    private static void AddPermissions(
        TapMoodDbContext db, GroupRole role, IEnumerable<string> permissions)
    {
        foreach (var value in permissions)
        {
            var parts = value.Split(':', 2);
            db.RolePermissions.Add(new RolePermission
            {
                Id = Guid.NewGuid(), RoleId = role.Id,
                Resource = parts[0], Action = parts[1]
            });
        }
    }
}
