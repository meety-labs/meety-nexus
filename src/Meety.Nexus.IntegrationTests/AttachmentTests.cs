using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Files;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Files in conversations: who sees them, what the store keeps, and what is cleaned up.</summary>
public sealed class AttachmentTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    /// <summary>The start of a PNG of 3 by 2 pixels: enough for the server to know it.</summary>
    private static readonly byte[] s_png =
    [
        0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A,
        0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 3, 0, 0, 0, 2, 8, 6, 0, 0, 0, 1, 2, 3, 4,
    ];

    [Fact]
    public async Task Uploaded_Sent_AndDownloadedByMembersOnly()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Accounts.Answer uploaded = await UploadAsync(scene.Alice, id, "../holiday/photo.png", s_png, "image/png");
        Assert.Equal(HttpStatusCode.Created, uploaded.Status);
        JsonElement file = uploaded.Body;
        Guid fileId = file.GetProperty("id").GetGuid();
        Assert.Equal(("photo.png", "image/png", s_png.Length, 3, 2, true, true), (file.GetProperty("name").GetString(), file.GetProperty("contentType").GetString(),
            file.GetProperty("size").GetInt32(), file.GetProperty("width").GetInt32(), file.GetProperty("height").GetInt32(), file.GetProperty("available").GetBoolean(),
            file.GetProperty("inline").GetBoolean()));

        // Not sent yet: only its uploader sees it.
        using (HttpResponseMessage own = await DownloadAsync(scene.Alice, id, fileId))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }

        Assert.Equal(Problems.AttachmentNotFound, await ProblemAsync(await DownloadAsync(scene.Bob, id, fileId)));

        Accounts.Answer sent = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = " ", attachments = new[] { fileId, fileId } });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        Assert.Equal(string.Empty, sent.Body.GetProperty("text").GetString());
        JsonElement seen = Assert.Single((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray());
        Assert.Equal(fileId, Assert.Single(seen.GetProperty("attachments").EnumerateArray()).GetProperty("id").GetGuid());

        using (HttpResponseMessage download = await DownloadAsync(scene.Bob, id, fileId))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(s_png, await download.Content.ReadAsByteArrayAsync(Cancelled));
            Assert.Equal(("attachment", "photo.png"), (download.Content.Headers.ContentDisposition?.DispositionType, download.Content.Headers.ContentDisposition?.FileNameStar));
            Assert.Contains("sandbox", download.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
            Assert.NotNull(download.Headers.ETag);
        }

        using (HttpResponseMessage inline = await DownloadAsync(scene.Bob, id, fileId, "?inline=true", new RangeHeaderValue(0, 3)))
        {
            Assert.Equal(HttpStatusCode.PartialContent, inline.StatusCode);
            Assert.Equal(s_png[..4], await inline.Content.ReadAsByteArrayAsync(Cancelled));
            Assert.Equal("inline", inline.Content.Headers.ContentDisposition?.DispositionType);
        }

        // Once sent, it belongs to its message.
        Assert.Equal(Problems.AttachmentNotFound, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Again", attachments = new[] { fileId } })).Type);
        Assert.Equal(Problems.AttachmentNotFound, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/attachments/{fileId}")).Type);
        Assert.Equal(Problems.ConversationNotFound, await ProblemAsync(await DownloadAsync(scene.Carol, id, fileId)));
        Assert.Equal(Problems.ConversationNotFound, (await UploadAsync(scene.Carol, id, "mine.txt", [1, 2, 3])).Type);
        Assert.Equal(1L, await scene.CountAsync("messages"));
    }

    [Fact]
    public async Task PhotoLocation_IsRemovedAsEachUserChose_AndNewUsersGetTheDefault()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        byte[] xmp = [.. "http://ns.adobe.com/xap/1.0/\0<exif:GPSLatitude>59,13</exif:GPSLatitude>"u8];
        byte[] photo = [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(xmp.Length + 2), .. xmp, 0xFF, 0xDA, 0, 4, 1, 2, 0xFF, 0xD9];
        Assert.True((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("removesPhotoLocation").GetBoolean());

        JsonElement cleaned = (await UploadAsync(scene.Alice, id, "photo.jpg", photo, "image/jpeg")).Body;
        Assert.True(cleaned.GetProperty("locationRemoved").GetBoolean());
        using (HttpResponseMessage own = await DownloadAsync(scene.Alice, id, cleaned.GetProperty("id").GetGuid()))
        {
            Assert.Equal([0xFF, 0xD8, 0xFF, 0xDA, 0, 4, 1, 2, 0xFF, 0xD9], await own.Content.ReadAsByteArrayAsync(Cancelled));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PatchAsync("/api/v1/account", new { removesPhotoLocation = false })).Status);
        Assert.False((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("removesPhotoLocation").GetBoolean());
        JsonElement kept = (await UploadAsync(scene.Alice, id, "photo.jpg", photo, "image/jpeg")).Body;
        Assert.False(kept.GetProperty("locationRemoved").GetBoolean());
        using (HttpResponseMessage own = await DownloadAsync(scene.Alice, id, kept.GetProperty("id").GetGuid()))
        {
            Assert.Equal(photo, await own.Content.ReadAsByteArrayAsync(Cancelled));
        }

        // The default of the installation applies to new accounts only.
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        Assert.True((await page.GetAsync("settings")).Body.GetProperty("newUsersRemovePhotoLocation").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await page.SendAsync(HttpMethod.Put, "settings", new { newUsersRemovePhotoLocation = false })).Status);
        Assert.Equal(HttpStatusCode.OK, (await page.SendAsync(HttpMethod.Put, "settings", new { newUsersRemovePhotoLocation = false })).Status);
        Assert.False((await page.GetAsync("settings")).Body.GetProperty("newUsersRemovePhotoLocation").GetBoolean());
        Assert.Equal(1L, await PostgresServer.ReadAsync<long>(scene.Connection, "SELECT count(*) FROM audit_records WHERE action = 'changesettings'"));
        Device dave = await scene.SignInAsync("dave");
        Assert.False((await dave.GetAsync("/api/v1/account")).Body.GetProperty("removesPhotoLocation").GetBoolean());
        Assert.True((await scene.Bob.GetAsync("/api/v1/account")).Body.GetProperty("removesPhotoLocation").GetBoolean());
    }

    [Fact]
    public async Task DeclaredVideo_IsPlayedInline_ButNeverReadAsAPage()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        JsonElement file = (await UploadAsync(scene.Alice, id, "clip.mp4", "<script>alert(1)</script>"u8.ToArray(), "video/mp4")).Body;
        Assert.Equal(("video/mp4", true), (file.GetProperty("contentType").GetString(), file.GetProperty("inline").GetBoolean()));

        using HttpResponseMessage inline = await DownloadAsync(scene.Alice, id, file.GetProperty("id").GetGuid(), "?inline=true");
        Assert.Equal(("inline", "video/mp4"), (inline.Content.Headers.ContentDisposition?.DispositionType, inline.Content.Headers.ContentType?.MediaType));
        Assert.Equal("nosniff", inline.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("sandbox", inline.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Limits_AreKept_AndNothingIsLeftOfRefusedUploads()
    {
        await using Scene scene = await SceneAsync(builder => builder.Configuration["Nexus:Attachments:MaxFileBytes"] = "1000",
            ("Nexus:Attachments:QuotaPerUserBytes", "2500"), ("Nexus:Attachments:MaxPerMessage", "2"));
        Guid id = await GroupAsync(scene, scene.Bob);
        JsonElement limits = (await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("attachments");
        Assert.Equal((1000L, 2, 2500L), (limits.GetProperty("maxFileBytes").GetInt64(), limits.GetProperty("maxPerMessage").GetInt32(), limits.GetProperty("quotaBytes").GetInt64()));

        Assert.Equal(Problems.FileTooLarge, (await UploadAsync(scene.Alice, id, "big.bin", new byte[1001])).Type);
        Assert.Equal(Problems.FileTooLarge, (await UploadAsync(scene.Alice, id, "big.bin", new byte[5000], chunked: true)).Type);
        Assert.Equal(Problems.InvalidAttachment, (await UploadAsync(scene.Alice, id, " ../ ", [1])).Type);
        Assert.Equal(0L, await scene.CountAsync("attachments"));
        Assert.Empty(StoredFiles(scene));

        Guid[] files = [.. await Task.WhenAll(Enumerable.Range(0, 3).Select(async number =>
            (await UploadAsync(scene.Alice, id, $"part{number}.txt", new byte[800])).Body.GetProperty("id").GetGuid()))];
        Assert.Equal(Problems.QuotaExceeded, (await UploadAsync(scene.Alice, id, "more.txt", new byte[800])).Type);
        Assert.Equal(Problems.QuotaExceeded, (await UploadAsync(scene.Alice, id, "tiny.txt", new byte[50], chunked: true)).Type); // No length: a whole file is held.
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(scene.Alice, id, "tiny.txt", new byte[50])).Status); // With it, 2450 of 2500 fit.
        Assert.Equal(Problems.TooManyAttachments, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "All", attachments = files })).Type);
        Assert.Equal(Problems.InvalidMessage, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = " " })).Type);
        Assert.Equal((0L, 0L), (await scene.CountAsync("messages"), await PostgresServer.ReadAsync<long>(scene.Connection, "SELECT last_sequence FROM conversations")));

        // Taken back, it no longer counts.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/attachments/{files[0]}")).Status);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(scene.Alice, id, "more.txt", new byte[800])).Status);
        Assert.Equal(Problems.AttachmentNotFound, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Gone", attachments = new[] { files[0] } })).Type);
    }

    [Fact]
    public async Task Housekeeping_RemovesWhatIsNoLongerNeeded_BothRowsAndBytes()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Guid deleted = await SendFileAsync(scene, id, "deleted.txt");
        Guid kept = await SendFileAsync(scene, id, "kept.txt");
        Guid unsent = (await UploadAsync(scene.Alice, id, "unsent.txt", [1, 2, 3])).Body.GetProperty("id").GetGuid();
        Guid message = Assert.Single((await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray(),
            item => item.GetProperty("attachments")[0].GetProperty("id").GetGuid() == deleted).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{message}")).Status);
        Assert.Equal(3, StoredFiles(scene).Length);

        await CleanAsync(scene);
        Assert.Equal(2, StoredFiles(scene).Length); // The file of the deleted message.
        using (HttpResponseMessage own = await DownloadAsync(scene.Alice, id, unsent))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }


        scene.Clock.Forward(TimeSpan.FromHours(25));
        await CleanAsync(scene);
        Assert.Equal((1L, kept), (await scene.CountAsync("attachments"), await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT id FROM attachments")));
        Assert.Single(StoredFiles(scene));

        // A deleted conversation takes its files along.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}")).Status);
        await CleanAsync(scene);
        Assert.Equal(0L, await scene.CountAsync("attachments"));
        Assert.Empty(StoredFiles(scene));
    }

    [Fact]
    public async Task FileThatCannotBeDeleted_HoldsUpNoOther_AndIsTriedAgainLater()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        await SendFileAsync(scene, id, "one.txt");
        await SendFileAsync(scene, id, "two.txt");
        foreach (JsonElement message in (await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray())
        {
            Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{message.GetProperty("id").GetGuid()}")).Status);
        }

        // One object cannot be deleted for as long as a folder stands in its place.
        string stuck = StoredFiles(scene)[0];
        File.Delete(stuck);
        Directory.CreateDirectory(stuck);
        await File.WriteAllBytesAsync(Path.Combine(stuck, "inside"), [1], Cancelled);

        await CleanAsync(scene);
        Assert.Equal(1L, await scene.CountAsync("attachments")); // The other one went.
        Directory.Delete(stuck, recursive: true);
        await File.WriteAllBytesAsync(stuck, [1], Cancelled);
        await CleanAsync(scene);
        Assert.Equal(1L, await scene.CountAsync("attachments")); // It waits before it is tried again.

        scene.Clock.Forward(AttachmentHousekeeping.RetryAfter + TimeSpan.FromMinutes(1));
        await CleanAsync(scene);
        Assert.Equal(0L, await scene.CountAsync("attachments"));
        Assert.Empty(StoredFiles(scene));
    }

    [Fact]
    public async Task RepeatedSend_IsTheSameOnlyWithTheSameFiles()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Guid one = (await UploadAsync(scene.Alice, id, "one.txt", [1])).Body.GetProperty("id").GetGuid();
        Guid two = (await UploadAsync(scene.Alice, id, "two.txt", [2])).Body.GetProperty("id").GetGuid();
        Guid request = Guid.NewGuid();
        Task<Accounts.Answer> Send(params Guid[] files) =>
            scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Files", attachments = files });

        Accounts.Answer first = await Send(one, two);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Accounts.Answer again = await Send(two, one, two);
        Assert.Equal((HttpStatusCode.Created, first.Body.GetProperty("id").GetGuid()), (again.Status, again.Body.GetProperty("id").GetGuid()));
        foreach (Guid[] other in (Guid[][])[[one], [], [one, Guid.NewGuid()]])
        {
            Accounts.Answer refused = await Send(other);
            Assert.Equal((HttpStatusCode.Conflict, Problems.RequestIdReused), (refused.Status, refused.Type));
        }

        Assert.Equal(1L, await scene.CountAsync("messages"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FileThatExpiresWhileItIsSent_IsEitherSentWhole_OrNotAtAll(bool housekeepingFirst)
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Guid fresh = (await UploadAsync(scene.Alice, id, "fresh.txt", [1])).Body.GetProperty("id").GetGuid();
        Guid expiring = (await UploadAsync(scene.Alice, id, "expiring.txt", [2])).Body.GetProperty("id").GetGuid();
        await PostgresServer.ExecuteAsync(scene.Connection, $"UPDATE attachments SET created_at = created_at - interval '2 days' WHERE id = '{expiring}'");
        Task<Accounts.Answer> Send() => scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Both", attachments = new[] { fresh, expiring } });

        // Both queue up for the expiring file, in the order of the test; then the first one decides.
        Task<Accounts.Answer>? sent = null;
        Task? cleaned = null;
        await scene.Server.Changes.RunAsync([], async change =>
        {
            await change.Database.Database.ExecuteSqlAsync($"SELECT 1 FROM attachments WHERE id = {expiring} FOR UPDATE", Cancelled);
            if (housekeepingFirst)
            {
                cleaned = CleanAsync(scene);
                await scene.UntilSomebodyWaitsAsync();
                sent = Send();
            }
            else
            {
                sent = Send();
                await scene.UntilSomebodyWaitsAsync();
                cleaned = CleanAsync(scene);
            }

            await scene.UntilSomebodyWaitsAsync(2);
            return true;
        }, Cancelled);
        await cleaned!;

        Accounts.Answer answer = await sent!;
        long attached = await PostgresServer.ReadAsync<long>(scene.Connection, $"SELECT count(*) FROM attachments WHERE attached_at IS NOT NULL");
        if (housekeepingFirst)
        {
            Assert.Equal(Problems.AttachmentNotFound, answer.Type);
            Assert.Equal((0L, 0L), (attached, await scene.CountAsync("messages")));
            Assert.Equal("ready", await PostgresServer.ReadAsync<string>(scene.Connection, $"SELECT state FROM attachments WHERE id = '{fresh}'"));
        }
        else
        {
            Assert.Equal(HttpStatusCode.Created, answer.Status);
            Assert.Equal([fresh, expiring], Files(answer.Body));
            Assert.Equal(2L, attached);
            await CleanAsync(scene);
            Assert.Equal(2, StoredFiles(scene).Length);
        }
    }

    [Fact]
    public async Task EditedMessage_GainsAndLosesFiles_AndKeepsTextOrFiles()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Guid first = await SendFileAsync(scene, id, "first.txt");
        Guid message = (await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages")[0].GetProperty("id").GetGuid();
        string path = $"/api/v1/conversations/{id}/messages/{message}";
        Guid second = (await UploadAsync(scene.Alice, id, "second.txt", [5, 6])).Body.GetProperty("id").GetGuid();

        // Without attachments the files stay; with them the message gets exactly those.
        Accounts.Answer kept = await scene.Alice.PatchAsync(path, new { text = "only text", expectedContentRevision = 1 });
        Assert.Equal([first], Files(kept.Body));
        Accounts.Answer swapped = await scene.Alice.PatchAsync(path, new { text = "", attachments = new[] { second }, expectedContentRevision = 2 });
        Assert.Equal(HttpStatusCode.OK, swapped.Status);
        Assert.Equal([second], Files(swapped.Body));
        Assert.Equal("", swapped.Body.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.String, swapped.Body.GetProperty("editedAt").ValueKind);
        Assert.Equal("deleting", await PostgresServer.ReadAsync<string>(scene.Connection, $"SELECT state FROM attachments WHERE id = '{first}'"));

        // A removed file cannot come back, others' uploads cannot be taken, and something must stay.
        Assert.Equal(Problems.AttachmentNotFound, (await scene.Alice.PatchAsync(path, new { text = "x", attachments = new[] { second, first }, expectedContentRevision = 3 })).Type);
        Guid bobs = (await UploadAsync(scene.Bob, id, "bob.txt", [7])).Body.GetProperty("id").GetGuid();
        Assert.Equal(Problems.AttachmentNotFound, (await scene.Alice.PatchAsync(path, new { text = "x", attachments = new[] { second, bobs }, expectedContentRevision = 3 })).Type);
        Assert.Equal(Problems.InvalidMessage, (await scene.Alice.PatchAsync(path, new { text = " ", attachments = Array.Empty<Guid>(), expectedContentRevision = 3 })).Type);
        Assert.Equal(Problems.NotTheAuthor, (await scene.Bob.PatchAsync(path, new { text = "x", attachments = Array.Empty<Guid>(), expectedContentRevision = 3 })).Type);
        Assert.Equal([second], Files((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages")[0]));

        // With text, the last file may go too.
        Assert.Empty(Files((await scene.Alice.PatchAsync(path, new { text = "words", attachments = Array.Empty<Guid>(), expectedContentRevision = 3 })).Body));
    }

    [Fact]
    public async Task LostFile_StaysVisible_ButCannotBeOpened()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Guid file = await SendFileAsync(scene, id, "report.pdf");
        string position = (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("position").GetString()!;
        File.Delete(Assert.Single(StoredFiles(scene)));

        Assert.Equal(Problems.AttachmentLost, await ProblemAsync(await DownloadAsync(scene.Bob, id, file)));
        JsonElement changed = Assert.Single((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/changes?after={position}")).Body.GetProperty("messages").EnumerateArray());
        JsonElement lost = Assert.Single(changed.GetProperty("attachments").EnumerateArray());
        Assert.Equal(("report.pdf", false, false), (lost.GetProperty("name").GetString(), lost.GetProperty("available").GetBoolean(), lost.GetProperty("inline").GetBoolean()));
        Assert.Equal(Problems.AttachmentLost, await ProblemAsync(await DownloadAsync(scene.Alice, id, file)));
    }

    [Fact]
    public async Task StoreOfAnotherInstallation_IsLeftAlone()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene, scene.Bob);
        Guid file = await SendFileAsync(scene, id, "first.txt");
        string marker = Path.Combine(RunningServer.FilesFolder(scene.Connection), "nexus-store.json");
        Assert.Contains((await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT installation FROM file_store")).ToString(),
            await File.ReadAllTextAsync(marker, Cancelled), StringComparison.Ordinal);

        // As if the folder of another installation was mounted: nothing is written to it or deleted from it.
        await File.WriteAllTextAsync(marker, $$"""{"Installation":"{{Guid.NewGuid()}}"}""", Cancelled);
        Guid message = Assert.Single((await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{message}")).Status);
        await CleanAsync(scene);

        Assert.NotNull(scene.Server.Services.GetRequiredService<AttachmentStore>().Problem);
        Assert.Single(StoredFiles(scene));
        Assert.Equal(Problems.FilesUnavailable, (await UploadAsync(scene.Alice, id, "note.txt", [1])).Type);
        Assert.Equal(Problems.FilesUnavailable, await ProblemAsync(await DownloadAsync(scene.Alice, id, file)));
        Assert.Equal(HttpStatusCode.Created, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Still works" })).Status);
    }

    [Fact]
    public async Task SwitchedOff_NothingIsOffered()
    {
        await using Scene scene = await SceneAsync(builder => builder.Configuration["Nexus:Attachments:Enabled"] = "false");
        Guid id = await GroupAsync(scene, scene.Bob);
        Assert.Equal(JsonValueKind.Null, (await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("attachments").ValueKind);
        Assert.Equal(Problems.SwitchedOff, (await UploadAsync(scene.Alice, id, "note.txt", [1])).Type);
        Assert.Equal(Problems.FilesUnavailable, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Hi", attachments = new[] { Guid.NewGuid() } })).Type);
    }

    /// <summary>Without the background round: the tests run it.</summary>
    private static void Quiet(Microsoft.AspNetCore.Builder.WebApplicationBuilder builder) =>
        RunningServer.Without(builder, typeof(AttachmentHousekeeping));

    private async Task<Scene> SceneAsync(Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null, params (string Key, string Value)[] settings) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            Quiet(builder);
            configure?.Invoke(builder);
            foreach ((string key, string value) in settings)
            {
                builder.Configuration[key] = value;
            }
        });

    private static async Task CleanAsync(Scene scene) =>
        await ActivatorUtilities.CreateInstance<AttachmentHousekeeping>(scene.Server.Services).CleanAsync(Cancelled);

    private static string[] StoredFiles(Scene scene)
    {
        string folder = scene.Server.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<FileStoreOptions>>().Value.Folder;
        return [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) != "nexus-store.json")];
    }

    private static async Task<Guid> GroupAsync(Scene scene, params Device[] members)
    {
        Accounts.Answer created = await scene.Alice.PostAsync("/api/v1/conversations", new { kind = "group", name = "Files", members = members.Select(member => member.User).ToArray() });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        return created.Body.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SendFileAsync(Scene scene, Guid id, string name)
    {
        Guid file = (await UploadAsync(scene.Alice, id, name, [1, 2, 3, 4])).Body.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = name, attachments = new[] { file } })).Status);
        return file;
    }

    private static Task<Accounts.Answer> UploadAsync(Device device, Guid id, string name, byte[] bytes, string type = "application/octet-stream", bool chunked = false) =>
        device.UploadAsync(id, name, bytes, type, chunked);

    private static Guid[] Files(JsonElement message) =>
        [.. message.GetProperty("attachments").EnumerateArray().Select(file => file.GetProperty("id").GetGuid())];

    private static async Task<HttpResponseMessage> DownloadAsync(Device device, Guid id, Guid file, string query = "", RangeHeaderValue? range = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"/api/v1/conversations/{id}/attachments/{file}{query}", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", device.Token);
        request.Headers.Range = range;
        return await device.Server.Client.SendAsync(request, Cancelled);
    }

    private static async Task<string?> ProblemAsync(HttpResponseMessage response)
    {
        using (response)
        {
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Cancelled)).GetProperty("type").GetString();
        }
    }
}
