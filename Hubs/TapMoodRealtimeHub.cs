using System.Security.Claims;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Data;
using TapMood.Api.Contracts;

namespace TapMood.Api.Hubs;

[Authorize]
public sealed class TapMoodRealtimeHub(TapMoodDbContext db) : Hub
{
    private static readonly ConcurrentDictionary<Guid, int> Connections = new();

    public override async Task OnConnectedAsync()
    {
        var userId = GetCurrentUserId();
        Connections.AddOrUpdate(userId, 1, (_, count) => count + 1);
        var currentUser = await db.Users.FindAsync(userId);
        if (currentUser is not null) { currentUser.LastActiveAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(); }
        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));

        var groupIds = await db.GroupMembers
            .Where(member => member.UserId == userId)
            .Select(member => member.GroupId)
            .ToListAsync();

        foreach (var groupId in groupIds)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupRoom(groupId));
        }

        var members = await db.GroupMembers.Include(member => member.User)
            .Where(member => groupIds.Contains(member.GroupId) && member.UserId != userId)
            .Select(member => member.User!).Distinct().ToListAsync();
        foreach (var member in members)
        {
            var visible = member.ActivityStatus != "invisible" && !member.HideActiveStatus;
            await Clients.Caller.SendAsync(
                "chat.presence.changed",
                new PresenceDto(
                    member.Id,
                    visible && Connections.ContainsKey(member.Id),
                    visible ? member.LastActiveAt : null,
                    visible));
        }
        if (currentUser is not null)
        {
            var visible = currentUser.ActivityStatus != "invisible" &&
                          !currentUser.HideActiveStatus;
            foreach (var groupId in groupIds)
                await Clients.OthersInGroup(GroupRoom(groupId)).SendAsync(
                    "chat.presence.changed",
                    new PresenceDto(
                        userId,
                        visible,
                        visible ? currentUser.LastActiveAt : null,
                        visible));
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = GetCurrentUserId();
        var remaining = Connections.AddOrUpdate(userId, 0, (_, count) => Math.Max(0, count - 1));
        if (remaining == 0) Connections.TryRemove(userId, out _);
        var user = await db.Users.FindAsync(userId);
        if (user is not null)
        {
            user.LastActiveAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            if (remaining == 0)
            {
                var visible = user.ActivityStatus != "invisible" &&
                              !user.HideActiveStatus;
                var groups = await db.GroupMembers.Where(member => member.UserId == userId).Select(member => member.GroupId).ToListAsync();
                foreach (var groupId in groups)
                    await Clients.Group(GroupRoom(groupId)).SendAsync(
                        "chat.presence.changed",
                        new PresenceDto(
                            userId,
                            false,
                            visible ? user.LastActiveAt : null,
                            visible));
            }
        }
        await base.OnDisconnectedAsync(exception);
    }

    public async Task SetTyping(Guid groupId, string recipientUserId, bool isTyping)
    {
        var userId = GetCurrentUserId();
        var member = await db.GroupMembers.Include(item => item.User).FirstOrDefaultAsync(item => item.GroupId == groupId && item.UserId == userId);
        if (member?.User is null) return;
        Guid? recipient = Guid.TryParse(recipientUserId, out var parsedRecipient) ? parsedRecipient : null;
        if (recipient.HasValue && await db.UserBlocks.AnyAsync(item =>
                (item.BlockerUserId == userId && item.BlockedUserId == recipient.Value) ||
                (item.BlockerUserId == recipient.Value && item.BlockedUserId == userId)))
            return;
        var payload = new TypingDto(groupId, userId, member.User.DisplayName, member.User.AvatarUrl, recipient, isTyping);
        if (recipient.HasValue)
            await Clients.Group(UserGroup(recipient.Value)).SendAsync("chat.typing.changed", payload);
        else
            await Clients.OthersInGroup(GroupRoom(groupId)).SendAsync("chat.typing.changed", payload);
    }

    public static string UserGroup(Guid userId) => $"user:{userId}";

    public static string GroupRoom(Guid groupId) => $"group:{groupId}";

    private Guid GetCurrentUserId()
    {
        var subject = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ??
                      Context.User?.FindFirstValue("sub");
        return Guid.TryParse(subject, out var userId)
            ? userId
            : TapMoodDbContext.CurrentUserId;
    }
}
