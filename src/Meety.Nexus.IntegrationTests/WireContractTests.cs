using System.Net;
using System.Net.Http.Headers;
using Meety.Nexus.Server.Messaging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What the published description promises about the wire: addresses of what was made, raw bytes and ranges.</summary>
public sealed class WireContractTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryCreated_NamesAnAddressThatLeadsToIt()
    {
        await using Scene scene = await SceneAsync();

        Uri groups = Address("/api/v1/conversations");
        Accounts.Answer group = await scene.Alice.PostAsync(groups.PathAndQuery, new { kind = "group", name = "Wire", members = new[] { scene.Bob.User } });
        Guid id = group.Body.GetProperty("id").GetGuid();
        Assert.Equal(id, (await scene.Alice.GetAsync(Resolved(groups, group).PathAndQuery)).Body.GetProperty("id").GetGuid());

        Accounts.Answer direct = await scene.Alice.PostAsync(groups.PathAndQuery, new { kind = "direct", with = scene.Carol.User });
        Assert.Equal(HttpStatusCode.Created, direct.Status);
        Assert.Equal(direct.Body.GetProperty("id").GetGuid(), (await scene.Alice.GetAsync(Resolved(groups, direct).PathAndQuery)).Body.GetProperty("id").GetGuid());

        Uri uploads = Address($"/api/v1/conversations/{id}/attachments");
        Accounts.Answer upload = await scene.Alice.UploadAsync(id, "bytes.bin", [1, 2, 3]);
        using (HttpResponseMessage file = await DownloadAsync(scene.Alice, Resolved(uploads, upload)))
        {
            Assert.Equal([1, 2, 3], await file.Content.ReadAsByteArrayAsync(Cancelled));
        }

        // Only files, without text: the schema leaves `text` out as the server does.
        Uri messages = Address($"/api/v1/conversations/{id}/messages");
        Accounts.Answer sent = await scene.Alice.PostAsync(messages.PathAndQuery, new { requestId = Guid.NewGuid(), attachments = new[] { upload.Body.GetProperty("id").GetGuid() } });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        Assert.Equal(string.Empty, sent.Body.GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync(Resolved(messages, sent).PathAndQuery)).Status);
    }

    [Fact]
    public async Task AnyBytes_ComeBackWhole_InRanges_AndNotAgain()
    {
        await using Scene scene = await SceneAsync();
        Guid id = (await scene.Alice.PostAsync("/api/v1/conversations", new { kind = "group", name = "Bytes" })).Body.GetProperty("id").GetGuid();
        byte[] bytes = [.. Enumerable.Range(0, 1024).Select(value => (byte)(value * 7))];
        Accounts.Answer upload = await scene.Alice.UploadAsync(id, "all.bin", bytes);
        Uri file = Resolved(Address($"/api/v1/conversations/{id}/attachments"), upload);

        EntityTagHeaderValue tag;
        using (HttpResponseMessage whole = await DownloadAsync(scene.Alice, file))
        {
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(bytes, await whole.Content.ReadAsByteArrayAsync(Cancelled));
            Assert.Contains("bytes", whole.Headers.AcceptRanges);
            tag = whole.Headers.ETag ?? throw new InvalidOperationException("No entity tag.");
        }

        using (HttpResponseMessage part = await DownloadAsync(scene.Alice, file, request => request.Headers.Range = new RangeHeaderValue(1000, null)))
        {
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(bytes[1000..], await part.Content.ReadAsByteArrayAsync(Cancelled));
            Assert.Equal((1000L, 1023L, 1024L), (part.Content.Headers.ContentRange?.From, part.Content.Headers.ContentRange?.To, part.Content.Headers.ContentRange?.Length));
        }

        using (HttpResponseMessage outside = await DownloadAsync(scene.Alice, file, request => request.Headers.Range = new RangeHeaderValue(5000, null)))
        {
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, outside.StatusCode);
            Assert.Equal(1024L, outside.Content.Headers.ContentRange?.Length);
        }

        using (HttpResponseMessage same = await DownloadAsync(scene.Alice, file, request => request.Headers.IfNoneMatch.Add(tag)))
        {
            Assert.Equal(HttpStatusCode.NotModified, same.StatusCode);
            Assert.Empty(await same.Content.ReadAsByteArrayAsync(Cancelled));
        }

        // A range of another file comes as the whole file.
        using HttpResponseMessage changed = await DownloadAsync(scene.Alice, file, request =>
        {
            request.Headers.Range = new RangeHeaderValue(0, 9);
            request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"other\""));
        });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(bytes, await changed.Content.ReadAsByteArrayAsync(Cancelled));
    }

    private static Uri Address(string path) => new($"http://localhost{path}");

    /// <summary>As a client does: the header against the address of the request.</summary>
    private static Uri Resolved(Uri request, Accounts.Answer answer)
    {
        Assert.Equal(HttpStatusCode.Created, answer.Status);
        return new Uri(request, answer.Headers.Location ?? throw new InvalidOperationException("No Location."));
    }

    private static async Task<HttpResponseMessage> DownloadAsync(Device device, Uri file, Action<HttpRequestMessage>? change = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(file.PathAndQuery, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", device.Token);
        change?.Invoke(request);
        return await device.Server.Client.SendAsync(request, Cancelled);
    }

    private async Task<Scene> SceneAsync() =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder => RunningServer.Without(builder, typeof(AttachmentHousekeeping)));
}
