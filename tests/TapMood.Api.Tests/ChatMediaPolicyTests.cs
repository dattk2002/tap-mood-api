using TapMood.Api.Services;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace TapMood.Api.Tests;

public sealed class ChatMediaPolicyTests
{
    [Fact]
    public void Video_policy_allows_five_minutes_and_250_megabytes()
    {
        Assert.Equal(250L * 1024 * 1024, ChatMediaPolicy.MaxVideoBytes);
        Assert.Equal(300_500, ChatMediaPolicy.MaxVideoDurationMs);
        Assert.True(ChatMediaPolicy.IsVideoContentType("video/mp4"));
        Assert.True(ChatMediaPolicy.IsVideoContentType("video/quicktime"));
        Assert.False(ChatMediaPolicy.IsVideoContentType("image/gif"));
    }

    [Fact]
    public void Request_limit_leaves_multipart_headroom()
    {
        Assert.True(ChatMediaPolicy.MaxRequestBytes > ChatMediaPolicy.MaxVideoBytes);
    }
}

public sealed class ChatMediaAttachmentEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Video_cannot_be_uploaded_with_another_attachment()
    {
        using var client = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Video Policy User",
                username = $"video{suffix}"[..12],
                email = $"video-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var groupResponse = await client.PostAsJsonAsync(
            "/api/groups",
            new
            {
                name = "Video Policy Group",
                description = "Upload policy",
                expectedMemberCount = 2
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, groupResponse.StatusCode);
        using var groupJson = JsonDocument.Parse(await groupResponse.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        var groupId = groupJson.RootElement.GetProperty("id").GetGuid();

        using var form = new MultipartFormDataContent();
        var video = new ByteArrayContent([0, 1, 2]);
        video.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        form.Add(video, "files", "clip.mp4");
        var image = new ByteArrayContent([3, 4, 5]);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(image, "files", "photo.jpg");

        using var response = await client.PostAsync(
            $"/api/groups/{groupId}/chat/media/jobs",
            form,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(
            "video_single_attachment",
            payload.RootElement.GetProperty("code").GetString());
    }
}

public sealed class ChatVideoUploadEndpointTests(TapMoodApiFactory factory)
    : IClassFixture<TapMoodApiFactory>
{
    [Fact]
    public async Task Chunk_upload_tracks_offset_and_rejects_stale_offset()
    {
        using var client = factory.CreateClient();
        var groupId = await RegisterAndCreateGroup(client);
        var bytes = new byte[] { 0, 1, 2, 3, 4, 5 };
        var uploadId = await CreateUpload(client, groupId, bytes.Length);

        using var first = await PatchChunk(client, uploadId, 0, bytes);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstJson = JsonDocument.Parse(
            await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, firstJson.RootElement.GetProperty("uploadedBytes").GetInt64());

        using var stale = await PatchChunk(client, uploadId, 0, bytes);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var staleJson = JsonDocument.Parse(
            await stale.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("upload_offset", staleJson.RootElement.GetProperty("code").GetString());

        using var snapshot = await client.GetAsync(
            $"/api/chat/video-uploads/{uploadId}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);
        using var snapshotJson = JsonDocument.Parse(
            await snapshot.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, snapshotJson.RootElement.GetProperty("uploadedBytes").GetInt64());

        using var completed = await client.PostAsJsonAsync<object?>(
            $"/api/chat/video-uploads/{uploadId}/complete",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        using var completedJson = JsonDocument.Parse(
            await completed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var jobId = completedJson.RootElement.GetProperty("jobId").GetGuid();

        using var repeated = await client.PostAsJsonAsync<object?>(
            $"/api/chat/video-uploads/{uploadId}/complete",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
        using var repeatedJson = JsonDocument.Parse(
            await repeated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(jobId, repeatedJson.RootElement.GetProperty("jobId").GetGuid());

        using var cancelled = await client.DeleteAsync(
            $"/api/chat/video-uploads/{uploadId}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
    }

    [Fact]
    public async Task Chunk_upload_rejects_an_invalid_sha256()
    {
        using var client = factory.CreateClient();
        var groupId = await RegisterAndCreateGroup(client);
        var uploadId = await CreateUpload(client, groupId, 3);
        using var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/chat/video-uploads/{uploadId}")
        {
            Content = content
        };
        request.Headers.Add("Upload-Offset", "0");
        request.Headers.Add("X-Chunk-SHA256", new string('0', 64));

        using var response = await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("chunk_hash", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task User_can_have_at_most_two_active_video_uploads()
    {
        using var client = factory.CreateClient();
        var groupId = await RegisterAndCreateGroup(client);
        await CreateUpload(client, groupId, 10, "one.mp4");
        await CreateUpload(client, groupId, 10, "two.mp4");

        using var third = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/chat/video-uploads",
            UploadRequest(10, "three.mp4"),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        using var payload = JsonDocument.Parse(
            await third.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("upload_quota", payload.RootElement.GetProperty("code").GetString());
    }

    private static async Task<Guid> RegisterAndCreateGroup(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N");
        using var registered = await client.PostAsJsonAsync(
            "/api/auth/register",
            new
            {
                displayName = "Chunk Upload User",
                username = $"chunk{suffix}"[..12],
                email = $"chunk-{suffix}@example.test",
                password = "Correct-Horse-123!"
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        using var group = await client.PostAsJsonAsync(
            "/api/groups",
            new
            {
                name = "Chunk Upload Group",
                description = "Resumable video tests",
                expectedMemberCount = 2
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, group.StatusCode);
        using var json = JsonDocument.Parse(
            await group.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static object UploadRequest(long bytes, string fileName) => new
    {
        fileName,
        contentType = "video/mp4",
        totalBytes = bytes,
        fingerprint = $"{fileName}:{bytes}",
        message = "",
        recipientUserId = (Guid?)null,
        replyToMessageId = (Guid?)null
    };

    private static async Task<Guid> CreateUpload(
        HttpClient client,
        Guid groupId,
        long bytes,
        string fileName = "clip.mp4")
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/groups/{groupId}/chat/video-uploads",
            UploadRequest(bytes, fileName),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PatchChunk(
        HttpClient client,
        Guid uploadId,
        long offset,
        byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/chat/video-uploads/{uploadId}")
        {
            Content = content
        };
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Headers.Add(
            "X-Chunk-SHA256",
            Convert.ToHexString(SHA256.HashData(bytes)));
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
