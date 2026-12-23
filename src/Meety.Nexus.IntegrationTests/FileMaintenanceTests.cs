using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Files;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The checks that keep the file store and the database in step, and what administrators see and do of them.</summary>
public sealed class FileMaintenanceTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    private static readonly DateTime LongAgo = DateTime.UtcNow.AddDays(-2);

    [Fact]
    public async Task Verification_FindsLostFiles_AndThoseThatAreBack()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene);
        await SendFileAsync(scene, id);
        string stored = Assert.Single(Objects(scene));
        byte[] bytes = await File.ReadAllBytesAsync(stored, Cancelled);
        AdminPage page = await AdminPage.SignInAsync(scene.Server);

        File.Delete(stored);
        Assert.Equal("1 1 0", Outcome(await JobAsync(page, "files/verify", new { lostOnly = false }, "verify")));
        Assert.False(FileOf(await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).GetProperty("available").GetBoolean());

        // Put back, for example from a backup: found again by a check of the lost files.
        await File.WriteAllBytesAsync(stored, bytes, Cancelled);
        Assert.Equal("1 0 1", Outcome(await JobAsync(page, "files/verify", new { lostOnly = true }, "verify")));
        Assert.True(FileOf(await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).GetProperty("available").GetBoolean());

        // Bytes of another size are not the file.
        await File.WriteAllBytesAsync(stored, [1], Cancelled);
        Assert.Equal("1 1 0", Outcome(await JobAsync(page, "files/verify", new { lostOnly = false }, "verify")));

        JsonElement status = (await page.GetAsync("files")).Body;
        Assert.Equal(("lost", 1, 0), (Assert.Single(status.GetProperty("states").EnumerateArray()).GetProperty("state").GetString(),
            status.GetProperty("states")[0].GetProperty("count").GetInt32(), status.GetProperty("unchecked").GetInt32()));
        Assert.Equal((3L, 3L), (await CountAsync(scene, "audit_records WHERE action = 'verifyfiles'"),
            await CountAsync(scene, "audit_records WHERE action = 'jobdone' AND count = 1")));

        static string Outcome(JsonElement outcome) =>
            $"{outcome.GetProperty("checked").GetInt32()} {outcome.GetProperty("lost").GetInt32()} {outcome.GetProperty("found").GetInt32()}";
    }

    [Fact]
    public async Task Sweep_SetsAsideObjectsWithoutRecords_AfterTheGracePeriod_AndPutsThemBack()
    {
        await using Scene scene = await SceneAsync();
        await SendFileAsync(scene, await GroupAsync(scene));
        string orphan = Orphan(scene, LongAgo);
        string fresh = Orphan(scene, DateTime.UtcNow);
        AdminPage page = await AdminPage.SignInAsync(scene.Server);

        Assert.Equal("3 1 0 False", Outcome(await JobAsync(page, "files/sweep", new { dryRun = true, force = false }, "sweep")));
        Assert.True(File.Exists(orphan));
        Assert.Contains("3 objects, 1 without a record", await DoAsync(scene, "files", "sweep"), StringComparison.Ordinal);

        Assert.Equal("3 1 1 False", Outcome(await JobAsync(page, "files/sweep", new { dryRun = false, force = false }, "sweep")));
        Assert.Equal((false, true, 3), (File.Exists(orphan), File.Exists(fresh), Objects(scene).Length + Quarantined(scene).Length));
        JsonElement status = (await page.GetAsync("files")).Body;
        Assert.Equal(1, status.GetProperty("quarantine").GetProperty("count").GetInt32());
        Assert.Equal(1, status.GetProperty("sweep").GetProperty("last").GetProperty("moved").GetInt32());
        Assert.Contains("Quarantine  1 objects", await DoAsync(scene, "files"), StringComparison.Ordinal);

        JsonElement restored = (await page.SendAsync(HttpMethod.Post, "files/quarantine/restore")).Body;
        Assert.Equal((1, 0), (restored.GetProperty("restored").GetInt32(), restored.GetProperty("found").GetInt32()));
        Assert.True(File.Exists(orphan));

        // Put back, it counts as new: the next sweep sets it aside again only after the grace period.
        Assert.Equal(0, (await JobAsync(page, "files/sweep", new { dryRun = false, force = false }, "sweep")).GetProperty("moved").GetInt32());
        File.SetLastWriteTimeUtc(orphan, LongAgo);
        await JobAsync(page, "files/sweep", new { dryRun = false, force = false }, "sweep");
        Assert.Equal(1, (await page.SendAsync(HttpMethod.Post, "files/quarantine/empty")).Body.GetProperty("deleted").GetInt32());
        Assert.Equal((2, 0), (Objects(scene).Length, Quarantined(scene).Length));
        Assert.Equal((1L, 1L), (await CountAsync(scene, "audit_records WHERE action = 'emptyquarantine'"),
            await CountAsync(scene, "audit_records WHERE action = 'restorefiles'")));
    }

    [Fact]
    public async Task Breaker_StopsASweepOfMany_UntilAnAdministratorForcesIt_AndARestoreCleanupPausesTheSweep()
    {
        await using Scene scene = await SceneAsync();
        await scene.Server.Services.GetRequiredService<AttachmentStore>().CheckAsync(Cancelled); // Marks the empty store.
        foreach (int _ in Enumerable.Range(0, FileChecks.BreakerFloor + 1))
        {
            Orphan(scene, LongAgo);
        }

        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        FileChecks checks = scene.Server.Services.GetRequiredService<FileChecks>();
        Assert.Equal("21 21 0 True", Outcome(await JobAsync(page, "files/sweep", new { dryRun = false, force = false }, "sweep")));
        Assert.Equal(21, Objects(scene).Length);
        Assert.Contains("STOPPED: too many", await DoAsync(scene, "files"), StringComparison.Ordinal);
        Assert.NotEqual(JsonValueKind.Null, (await page.GetAsync("files")).Body.GetProperty("sweep").GetProperty("pausedSince").ValueKind);
        Assert.Null(await checks.SweepAsync(dryRun: false, force: false, scheduled: true, Cancelled));

        Assert.Equal("21 21 21 False", Outcome(await JobAsync(page, "files/sweep", new { dryRun = false, force = true }, "sweep")));
        Assert.Equal(JsonValueKind.Null, (await page.GetAsync("files")).Body.GetProperty("sweep").GetProperty("pausedSince").ValueKind);
        Assert.NotNull(await checks.SweepAsync(dryRun: false, force: false, scheduled: true, Cancelled));

        await page.SendAsync(HttpMethod.Post, "recovery/cleanup");
        Assert.Null(await checks.SweepAsync(dryRun: false, force: false, scheduled: true, Cancelled));
        Assert.Contains("WAITING since", await DoAsync(scene, "files"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoreOfAnotherInstallation_IsNeitherCheckedNorSwept()
    {
        await using Scene scene = await SceneAsync();
        await SendFileAsync(scene, await GroupAsync(scene));
        string marker = Path.Combine(Folder(scene), "nexus-store.json");
        await File.WriteAllTextAsync(marker, $$"""{"Installation":"{{Guid.NewGuid()}}"}""", Cancelled);
        await scene.Server.Services.GetRequiredService<AttachmentStore>().CheckAsync(Cancelled);
        Orphan(scene, LongAgo);
        AdminPage page = await AdminPage.SignInAsync(scene.Server);

        foreach ((string path, object? content) in ((string, object?)[])[("files/verify", new { lostOnly = false }), ("files/sweep", new { dryRun = false, force = true }),
            ("files/quarantine/restore", null), ("files/quarantine/empty", null)])
        {
            AdminPage.Answer refused = await page.SendAsync(HttpMethod.Post, path, content);
            Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.FilesUnavailable), (refused.Status, refused.Body.GetProperty("type").GetString()));
        }

        JsonElement status = (await page.GetAsync("files")).Body;
        Assert.Equal((false, "The file store belongs to another installation."), (status.GetProperty("available").GetBoolean(), status.GetProperty("problem").GetString()));
        Assert.Equal(2, Objects(scene).Length);
    }

    [Fact]
    public async Task Job_IsOneOfItsKindAtATime_AndKnownAtItsAddress()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        AdminJobs jobs = scene.Server.Services.GetRequiredService<AdminJobs>();
        (JobInfo held, bool started) = jobs.Reserve(JobKind.VerifyFiles); // As if a check were running.
        Assert.True(started);

        AdminPage.Answer second = await page.SendAsync(HttpMethod.Post, "files/verify", new { lostOnly = false });
        Assert.Equal((HttpStatusCode.Conflict, Problems.JobRunning, held.Id), (second.Status, second.Body.GetProperty("type").GetString(),
            second.Body.GetProperty("job").GetProperty("id").GetGuid()));
        Assert.Equal("running", (await page.GetAsync($"jobs/{held.Id}")).Body.GetProperty("state").GetString());
        await JobAsync(page, "files/sweep", new { dryRun = true, force = false }, "sweep"); // Another kind runs.

        jobs.Run(held, (_, _) => throw new InvalidOperationException("Broken store"), _ => Task.CompletedTask);
        JsonElement failed = await UntilEndedAsync(page, held.Id);
        Assert.Equal(("failed", JsonValueKind.Null), (failed.GetProperty("state").GetString(), failed.GetProperty("verify").ValueKind));
        Assert.Equal(Problems.JobNotFound, (await page.GetAsync($"jobs/{Guid.NewGuid()}")).Body.GetProperty("type").GetString());
        Assert.Equal(0L, await CountAsync(scene, "audit_records WHERE action = 'sweepfiles'")); // A dry run is no change.
    }

    /// <summary>Begins the job, follows it to its end, and gives its outcome.</summary>
    private static async Task<JsonElement> JobAsync(AdminPage page, string path, object content, string outcome)
    {
        AdminPage.Answer begun = await page.SendAsync(HttpMethod.Post, path, content);
        Assert.True(begun.Status == HttpStatusCode.Accepted, begun.Body.ToString());
        JsonElement job = await UntilEndedAsync(page, begun.Body.GetProperty("id").GetGuid());
        Assert.Equal("done", job.GetProperty("state").GetString());
        return job.GetProperty(outcome);
    }

    private static async Task<JsonElement> UntilEndedAsync(AdminPage page, Guid id)
    {
        for (int attempt = 0; ; attempt++)
        {
            JsonElement job = (await page.GetAsync($"jobs/{id}")).Body;
            if (job.GetProperty("state").GetString() != "running" || attempt == 200)
            {
                return job;
            }

            await Task.Delay(50, Cancelled);
        }
    }

    private static string Outcome(JsonElement sweep) =>
        $"{sweep.GetProperty("listed").GetInt32()} {sweep.GetProperty("orphans").GetInt32()} {sweep.GetProperty("moved").GetInt32()} {sweep.GetProperty("tripped").GetBoolean()}";

    private async Task<Scene> SceneAsync() =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder => RunningServer.Without(builder, typeof(AttachmentHousekeeping)));

    private static string Folder(Scene scene) => scene.Server.Services.GetRequiredService<IOptions<FileStoreOptions>>().Value.Folder;

    private static string[] Objects(Scene scene) =>
        [.. Directory.EnumerateDirectories(Folder(scene)).Where(folder => Path.GetFileName(folder) is not ("tmp" or "trash"))
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))];

    private static string[] Quarantined(Scene scene)
    {
        string trash = Path.Combine(Folder(scene), "trash");
        return Directory.Exists(trash) ? Directory.GetFiles(trash, "*", SearchOption.AllDirectories) : [];
    }

    /// <summary>An object that no record knows, as after a restore of an older database.</summary>
    private static string Orphan(Scene scene, DateTime writtenAt)
    {
        string hex = Guid.NewGuid().ToString("N");
        string path = Path.Combine(Folder(scene), hex[30..32], hex[28..30], hex);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetLastWriteTimeUtc(path, writtenAt);
        return path;
    }

    private static Task<long> CountAsync(Scene scene, string from) => PostgresServer.ReadAsync<long>(scene.Connection, $"SELECT count(*) FROM {from}");

    private static async Task<string> DoAsync(Scene scene, params string[] command)
    {
        (int exitCode, string output, string error) = await scene.Server.CommandAsync(command);
        Assert.Equal((0, string.Empty), (exitCode, error));
        return output;
    }

    private static JsonElement FileOf(Accounts.Answer messages) =>
        Assert.Single(Assert.Single(messages.Body.GetProperty("messages").EnumerateArray()).GetProperty("attachments").EnumerateArray());

    private static async Task<Guid> GroupAsync(Scene scene)
    {
        Accounts.Answer created = await scene.Alice.PostAsync("/api/v1/conversations", new { kind = "group", name = "Files", members = new[] { scene.Bob.User } });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        return created.Body.GetProperty("id").GetGuid();
    }

    private static async Task SendFileAsync(Scene scene, Guid id)
    {
        using ByteArrayContent content = new([1, 2, 3, 4]);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        Accounts.Answer uploaded = await scene.Alice.Server.SendAsync(HttpMethod.Post, $"/api/v1/conversations/{id}/attachments?name=a.txt", content, scene.Alice.Token);
        Guid file = uploaded.Body.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages",
            new { requestId = Guid.NewGuid(), text = "a", attachments = new[] { file } })).Status);
    }
}
