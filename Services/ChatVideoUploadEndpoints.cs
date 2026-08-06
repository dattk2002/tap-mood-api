using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using TapMood.Api.Contracts;
using TapMood.Api.Data;

namespace TapMood.Api.Services;

public sealed record ChatVideoUploadPauseRequest(bool Paused);

public static class ChatVideoUploadEndpoints
{
    public static void MapChatVideoUploadEndpoints(this WebApplication app)
    {
        app.MapPost(
            "/api/groups/{groupId:guid}/chat/video-uploads",
            async (
                Guid groupId,
                ChatVideoUploadCreateRequest request,
                ClaimsPrincipal principal,
                TapMoodDbContext db,
                ChatVideoUploadService uploads,
                CancellationToken cancellationToken) =>
            {
                var userId = GetCurrentUserId(principal);
                if (!await IsGroupMember(db, groupId, userId, cancellationToken))
                    return Results.Forbid();
                if (request.RecipientUserId is { } recipientId)
                {
                    if (recipientId == userId ||
                        !await IsGroupMember(db, groupId, recipientId, cancellationToken))
                        return Results.Forbid();
                    if (await IsBlockedEitherWay(
                            db,
                            userId,
                            recipientId,
                            cancellationToken))
                        return Results.Forbid();
                }
                try
                {
                    var result = await uploads.CreateAsync(
                        groupId,
                        userId,
                        request,
                        cancellationToken);
                    return Results.Created(
                        $"/api/chat/video-uploads/{result.Id}",
                        result);
                }
                catch (ChatVideoUploadException error)
                {
                    return UploadError(error);
                }
            })
            .WithTags("Chat")
            .WithName("CreateChatVideoUpload")
            .RequireAuthorization();

        app.MapGet(
            "/api/chat/video-uploads/{uploadId:guid}",
            async (
                Guid uploadId,
                ClaimsPrincipal principal,
                ChatVideoUploadService uploads,
                CancellationToken cancellationToken) =>
            {
                var result = await uploads.GetAsync(
                    uploadId,
                    GetCurrentUserId(principal),
                    cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            })
            .WithTags("Chat")
            .WithName("GetChatVideoUpload")
            .RequireAuthorization();

        app.MapMethods(
            "/api/chat/video-uploads/{uploadId:guid}",
            ["PATCH"],
            async (
                Guid uploadId,
                HttpRequest request,
                ClaimsPrincipal principal,
                ChatVideoUploadService uploads,
                CancellationToken cancellationToken) =>
            {
                if (!long.TryParse(request.Headers["Upload-Offset"], out var offset) ||
                    offset < 0)
                    return Results.BadRequest(ErrorResponse.From(
                        "upload_offset",
                        "Upload-Offset không hợp lệ."));
                var hash = request.Headers["X-Chunk-SHA256"].ToString();
                var contentLength = request.ContentLength ?? -1;
                try
                {
                    var result = await uploads.AppendAsync(
                        uploadId,
                        GetCurrentUserId(principal),
                        offset,
                        hash,
                        request.Body,
                        contentLength,
                        cancellationToken);
                    return Results.Ok(result);
                }
                catch (ChatVideoUploadException error)
                {
                    return UploadError(error);
                }
            })
            .DisableAntiforgery()
            .WithTags("Chat")
            .WithName("AppendChatVideoUpload")
            .RequireAuthorization();

        app.MapPut(
            "/api/chat/video-uploads/{uploadId:guid}/pause",
            async (
                Guid uploadId,
                ChatVideoUploadPauseRequest request,
                ClaimsPrincipal principal,
                ChatVideoUploadService uploads,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    return Results.Ok(await uploads.PauseAsync(
                        uploadId,
                        GetCurrentUserId(principal),
                        request.Paused,
                        cancellationToken));
                }
                catch (ChatVideoUploadException error)
                {
                    return UploadError(error);
                }
            })
            .WithTags("Chat")
            .WithName("PauseChatVideoUpload")
            .RequireAuthorization();

        app.MapPost(
            "/api/chat/video-uploads/{uploadId:guid}/complete",
            async (
                Guid uploadId,
                ClaimsPrincipal principal,
                ChatVideoUploadService uploads,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    return Results.Accepted(
                        value: await uploads.CompleteAsync(
                            uploadId,
                            GetCurrentUserId(principal),
                            cancellationToken));
                }
                catch (ChatVideoUploadException error)
                {
                    return UploadError(error);
                }
            })
            .WithTags("Chat")
            .WithName("CompleteChatVideoUpload")
            .RequireAuthorization();

        app.MapDelete(
            "/api/chat/video-uploads/{uploadId:guid}",
            async (
                Guid uploadId,
                ClaimsPrincipal principal,
                ChatVideoUploadService uploads,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    await uploads.CancelAsync(
                        uploadId,
                        GetCurrentUserId(principal),
                        cancellationToken);
                    return Results.NoContent();
                }
                catch (ChatVideoUploadException error)
                {
                    return UploadError(error);
                }
            })
            .WithTags("Chat")
            .WithName("CancelChatVideoUpload")
            .RequireAuthorization();
    }

    private static IResult UploadError(ChatVideoUploadException error) =>
        Results.Json(
            ErrorResponse.From(error.Code, error.Message),
            statusCode: error.StatusCode);

    private static async Task<bool> IsGroupMember(
        TapMoodDbContext db,
        Guid groupId,
        Guid userId,
        CancellationToken cancellationToken) =>
        await db.GroupMembers.AnyAsync(
            item => item.GroupId == groupId && item.UserId == userId,
            cancellationToken);

    private static async Task<bool> IsBlockedEitherWay(
        TapMoodDbContext db,
        Guid left,
        Guid right,
        CancellationToken cancellationToken) =>
        await db.UserBlocks.AnyAsync(item =>
                (item.BlockerUserId == left && item.BlockedUserId == right) ||
                (item.BlockerUserId == right && item.BlockedUserId == left),
            cancellationToken);

    private static Guid GetCurrentUserId(ClaimsPrincipal principal)
    {
        var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier) ??
                      principal.FindFirstValue("sub");
        return Guid.TryParse(subject, out var userId)
            ? userId
            : TapMoodDbContext.CurrentUserId;
    }
}
