using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TapMood.Api.Tests;

public sealed class RbacEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Group_creation_provisions_immutable_default_roles_and_custom_role_crud()
    {
        using var client = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Group Owner",
                username = $"owner{suffix}"[..12],
                email = $"owner-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var createdGroup = await client.PostAsJsonAsync(
            "/api/groups",
            new { name = "RBAC Group", description = "Permissions", expectedMemberCount = 4 },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, createdGroup.StatusCode);
        var groupJson = JsonDocument.Parse(await createdGroup.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var groupId = groupJson.RootElement.GetProperty("id").GetGuid();

        using var rolesResponse = await client.GetAsync(
            $"/api/groups/{groupId}/roles",
            TestContext.Current.CancellationToken);
        var roles = JsonDocument.Parse(await rolesResponse.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(["Owner", "Admin", "Moderator", "Member"],
            roles.RootElement.EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        var ownerRoleId = roles.RootElement[0].GetProperty("id").GetGuid();

        using var immutable = await client.PutAsJsonAsync(
            $"/api/groups/{groupId}/roles/{ownerRoleId}",
            new
            {
                name = "Changed Owner",
                color = "#123456",
                permissions = Array.Empty<string>(),
                position = 4
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, immutable.StatusCode);

        using var createdRole = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/roles",
            new
            {
                name = "Check-in helper",
                color = "#22C55E",
                permissions = new[] { "checkins:moderate" }
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, createdRole.StatusCode);
        var roleJson = JsonDocument.Parse(await createdRole.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        Assert.Contains("checkins:moderate",
            roleJson.RootElement.GetProperty("permissions").EnumerateArray()
                .Select(item => item.GetString()));

        using var invited = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/invites",
            new { emailOrPhone = $"member-{suffix}@example.test" },
            TestContext.Current.CancellationToken);
        var inviteJson = JsonDocument.Parse(await invited.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var inviteToken = inviteJson.RootElement.GetProperty("token").GetString();

        using var memberClient = factory.CreateClient();
        using var memberRegistered = await memberClient.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Group Member",
                username = $"member{suffix}"[..12],
                email = $"member-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        var memberAuth = JsonDocument.Parse(await memberRegistered.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var memberUserId = memberAuth.RootElement.GetProperty("user").GetProperty("id").GetGuid();
        using var accepted = await memberClient.PostAsJsonAsync(
            $"/api/invites/{inviteToken}/accept",
            new { },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var memberAccessResponse = await memberClient.GetAsync(
            $"/api/groups/{groupId}/me/access",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, memberAccessResponse.StatusCode);
        var memberAccess = JsonDocument.Parse(
            await memberAccessResponse.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
        Assert.DoesNotContain(
            "invite:create",
            memberAccess.RootElement.GetProperty("permissions")
                .EnumerateArray().Select(item => item.GetString()));

        using var forbidden = await memberClient.PostAsJsonAsync(
            $"/api/groups/{groupId}/roles",
            new
            {
                name = "Not allowed",
                color = "#334155",
                permissions = Array.Empty<string>()
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var adminRoleId = roles.RootElement[1].GetProperty("id").GetGuid();
        using var assigned = await client.PutAsJsonAsync(
            $"/api/groups/{groupId}/members/{memberUserId}/role",
            new { roleId = adminRoleId },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);

        var memberRoleId = roles.RootElement[3].GetProperty("id").GetGuid();
        using var cannotModifyEqualRole = await memberClient.PutAsJsonAsync(
            $"/api/groups/{groupId}/members/{memberUserId}/role",
            new { roleId = memberRoleId },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, cannotModifyEqualRole.StatusCode);

        using var adminAllowed = await memberClient.PostAsJsonAsync(
            $"/api/groups/{groupId}/roles",
            new
            {
                name = "Admin-created role",
                color = "#0EA5E9",
                permissions = new[] { "invite:create" }
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, adminAllowed.StatusCode);
        var adminCreatedRole = JsonDocument.Parse(
            await adminAllowed.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
        var adminCreatedRoleId = adminCreatedRole.RootElement
            .GetProperty("id").GetGuid();
        using var assignedMultiple = await client.PutAsJsonAsync(
            $"/api/groups/{groupId}/members/{memberUserId}/roles",
            new { roleIds = new[] { adminRoleId, adminCreatedRoleId } },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, assignedMultiple.StatusCode);
        var assignedMultipleJson = JsonDocument.Parse(
            await assignedMultiple.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(2, assignedMultipleJson.RootElement
            .GetProperty("roles").GetArrayLength());

        using var adminAccessResponse = await memberClient.GetAsync(
            $"/api/groups/{groupId}/me/access",
            TestContext.Current.CancellationToken);
        var adminAccess = JsonDocument.Parse(
            await adminAccessResponse.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
        Assert.Contains(
            "invite:create",
            adminAccess.RootElement.GetProperty("permissions")
                .EnumerateArray().Select(item => item.GetString()));

        using var lastAdminCannotLeave = await memberClient.PostAsJsonAsync(
            $"/api/groups/{groupId}/leave",
            new { successorOwnerUserId = (Guid?)null },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, lastAdminCannotLeave.StatusCode);

        using var reported = await memberClient.PostAsJsonAsync(
            "/api/reports",
            new
            {
                groupId,
                targetType = "user",
                targetId = memberUserId,
                reportedUserId = memberUserId,
                reason = "Safety test",
                details = "Integration report"
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, reported.StatusCode);
        var reportJson = JsonDocument.Parse(await reported.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var reportId = reportJson.RootElement.GetProperty("id").GetGuid();

        using var resolved = await client.PutAsJsonAsync(
            $"/api/groups/{groupId}/reports/{reportId}",
            new { status = "resolved", note = "Reviewed" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);

        using var banned = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/bans/{memberUserId}",
            new { reason = "Policy violation" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, banned.StatusCode);

        using var auditResponse = await client.GetAsync(
            $"/api/groups/{groupId}/audit-logs",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
        var auditJson = JsonDocument.Parse(await auditResponse.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        Assert.Contains(
            auditJson.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("action").GetString()),
            action => action == "member.banned");
    }
}
