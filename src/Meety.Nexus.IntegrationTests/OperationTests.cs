using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The state of the installation, what was done, and what helps after an incident or a restore.</summary>
public sealed class OperationTests(PostgresServer postgres) : IAsyncLifetime
{
    private FakeMeety _meety = null!;
    private string _meetyVersion = "0.5.2";

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task Status_ShowsEveryPart()
    {
        AnswerAsMeety();
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        await using Listener listening = await scene.Alice.ListenAsync();
        Guid declined = await CallAsync(scene.Alice, scene.Carol);
        await scene.Carol.ActAsync(declined, "decline");
        Guid call = await ReadyAsync(scene);

        JsonElement status = (await page.GetAsync("status")).Body;
        JsonElement server = status.GetProperty("server");
        Assert.True(server.GetProperty("ready").GetBoolean());
        Assert.Equal((1, JsonValueKind.Null), (server.GetProperty("openStreams").GetInt32(), server.GetProperty("processorPercent").ValueKind));
        JsonElement database = status.GetProperty("database");
        Assert.StartsWith("18.", database.GetProperty("version").GetString(), StringComparison.Ordinal);
        Assert.True(database.GetProperty("sizeBytes").GetInt64() > 1_000_000);
        Assert.InRange(database.GetProperty("connections").GetInt32(), 1, database.GetProperty("maxConnections").GetInt32());
        Assert.Equal("""{"users":3,"disabledUsers":0,"devices":3,"connectedDevices":1,"removedUsers":0}""", status.GetProperty("accounts").GetRawText());

        JsonElement calls = status.GetProperty("calls");
        JsonElement current = Assert.Single(calls.GetProperty("current").EnumerateArray());
        Assert.Equal((call.ToString()[..8], "Alice Ahl", "Bob Berg", "audio", "ready"), (
            Text(current, "id"), Text(current, "caller"), Text(current, "recipient"), Text(current, "type"), Text(current, "state")));
        Assert.Equal("""[{"outcome":"declined","count":1}]""", calls.GetProperty("lastDay").GetRawText());

        JsonElement meety = status.GetProperty("meety");
        Assert.Equal((true, true, "0.5.2", "created"), (
            meety.GetProperty("reachable").GetBoolean(), meety.GetProperty("integrationApi").GetBoolean(), Text(meety, "version"), Text(meety.GetProperty("lastRequest"), "result")));
        Assert.Equal(JsonValueKind.Null, meety.GetProperty("updateTo").ValueKind);
        Assert.DoesNotContain(call.ToString(), status.GetRawText(), StringComparison.Ordinal);

        // Nexus asks Meety without the key, and not once more for every look.
        await page.GetAsync("status");
        Assert.Equal(["GET /integration/openapi/v1.json  []", "GET /system/component-identity  []"], _meety.Requests.Where(request => request.StartsWith("GET", StringComparison.Ordinal)).Order());
        Assert.Contains("integration API on", await DoAsync(scene.Server, "status"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_OldMeety_SaysWhatItNeeds()
    {
        _meetyVersion = "0.4.2";
        AnswerAsMeety();
        await using Scene scene = await SceneAsync();
        JsonElement status = (await (await AdminPage.SignInAsync(scene.Server)).GetAsync("status")).Body;
        Assert.Equal("0.5.0", Text(status.GetProperty("meety"), "updateTo"));
        Assert.Contains("version 0.4.2 (TOO OLD, update to 0.5.0)", await DoAsync(scene.Server, "status"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_WithoutMeety_ShowsTheRest()
    {
        await using RunningServer server = await RunningServer.StartReadyAsync(await postgres.CreateDatabaseAsync());
        JsonElement status = (await (await AdminPage.SignInAsync(server)).GetAsync("status")).Body;
        Assert.False(status.GetProperty("meety").GetProperty("reachable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("meety").GetProperty("integrationApi").ValueKind);
        Assert.Equal(0, status.GetProperty("accounts").GetProperty("users").GetInt32());
        Assert.Contains("does not answer", await DoAsync(server, "status"), StringComparison.Ordinal);
    }

    /// <summary>One table is gone, so the questions about calls fail.</summary>
    [Fact]
    public async Task Status_PartThatCannotBeDetermined_IsMissing_AndNotZero()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        await PostgresServer.ExecuteAsync(scene.Connection, "ALTER TABLE calls RENAME TO elsewhere");
        JsonElement status = (await page.GetAsync("status")).Body;
        Assert.Equal((JsonValueKind.Null, 3), (status.GetProperty("calls").ValueKind, status.GetProperty("accounts").GetProperty("users").GetInt32()));
        Assert.Contains("Calls     not available", await DoAsync(scene.Server, "status"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_CanBeSearched_AndShowsTheNamesOfToday()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        await page.SendAsync(HttpMethod.Patch, $"users/{scene.Alice.User}", new { displayName = "Alicia" });
        await page.SendAsync(HttpMethod.Delete, $"users/{scene.Bob.User}");
        scene.Clock.Forward(TimeSpan.FromMinutes(1));
        DateTimeOffset later = scene.Clock.GetUtcNow();
        for (int n = 0; n < 51; n++)
        {
            await page.SendAsync(HttpMethod.Post, $"users/{scene.Carol.User}/code");
        }

        JsonElement newest = (await page.GetAsync("audit")).Body;
        Assert.Equal((50, true), (newest.GetProperty("records").GetArrayLength(), newest.GetProperty("more").GetBoolean()));
        JsonElement first = newest.GetProperty("records")[0];
        Assert.Equal(("createCode", "root", "carol", false, true), (
            Text(first, "action"), Text(first, "administratorName"), Text(first, "userName"), first.GetProperty("local").GetBoolean(), first.GetProperty("succeeded").GetBoolean()));
        long last = newest.GetProperty("records")[49].GetProperty("id").GetInt64();
        Assert.Equal("createCode", Text((await page.GetAsync($"audit?before={last}")).Body.GetProperty("records")[0], "action"));
        Assert.Equal(1, await CountAsync($"audit?before={last}&action=CreateCode&from={later:yyyy-MM-ddTHH:mm:ssZ}"));

        Assert.Equal(1, await CountAsync("audit?action=deleteUser"));
        JsonElement deleted = (await page.GetAsync($"audit?user={scene.Bob.User}&action=deleteUser")).Body.GetProperty("records")[0];
        Assert.Equal((scene.Bob.User, JsonValueKind.Null), (deleted.GetProperty("userId").GetGuid(), deleted.GetProperty("userName").ValueKind));
        Assert.Equal(0, await CountAsync($"audit?action=createCode&to={later:yyyy-MM-ddTHH:mm:ssZ}&from=2000-01-01T00:00:00Z&user={scene.Bob.User}&before=1"));
        Assert.Equal(HttpStatusCode.BadRequest, (await page.GetAsync("audit?action=nonsense")).Status);

        async Task<int> CountAsync(string path) => (await page.GetAsync(path)).Body.GetProperty("records").GetArrayLength();
    }

    [Fact]
    public async Task RevokeAll_NobodyIsSignedInAnyMore_ExceptTheAdministrator()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        string code = await scene.Server.CreateCodeAsync("carol");
        Guid call = await CallAsync(scene.Alice, scene.Bob);
        await using Listener stream = await scene.Bob.ListenAsync();

        scene.Clock.Forward(TimeSpan.FromMinutes(10));
        Assert.Equal(Problems.ConfirmationRequired, (await page.SendAsync(HttpMethod.Post, "recovery/revoke-all")).Type);
        Assert.Equal(3L, await scene.CountAsync("devices"));
        await page.SendAsync(HttpMethod.Post, "session/confirmation", new { password = AdminPage.Password });
        Assert.Equal("""{"users":3,"devices":3,"invitations":0}""", (await page.SendAsync(HttpMethod.Post, "recovery/revoke-all")).Body.GetRawText());

        foreach (Device device in (Device[])[scene.Alice, scene.Bob, scene.Carol])
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/api/v1/me")).Status);
        }

        while (await stream.NextAsync() is not null)
        {
            // News of the end of the call, perhaps. Then the stream ends.
        }

        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(code)).Type);
        Assert.NotEqual("connecting", await scene.StoredStateAsync(call));
        Assert.Equal(0L, await scene.CountAsync("active_calls"));
        Assert.Equal(HttpStatusCode.OK, (await page.GetAsync("session")).Status);
        Assert.Contains("--yes", (await scene.Server.CommandAsync("revoke-all")).Error, StringComparison.Ordinal);
        Assert.StartsWith("Signed out 0 devices of 0 users and withdrew 0 invitations.", await DoAsync(scene.Server, "revoke-all", "--yes"), StringComparison.Ordinal);
    }

    /// <summary>It stops at one user. Whoever was before is signed out, and the next attempt does the rest.</summary>
    [Fact]
    public async Task RevokeAll_WasInterrupted_AndIsStartedAgain()
    {
        await using Scene scene = await SceneAsync();
        Guid last = await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT id FROM users ORDER BY id DESC LIMIT 1");
        await PostgresServer.ExecuteAsync(scene.Connection, $"ALTER TABLE audit_records ADD CONSTRAINT interrupted CHECK (user_id IS DISTINCT FROM '{last}') NOT VALID");
        Assert.NotEqual(0, (await scene.Server.CommandAsync("revoke-all", "--yes")).ExitCode);
        Assert.True(await scene.CountAsync("devices") >= 1);
        await PostgresServer.ExecuteAsync(scene.Connection, "ALTER TABLE audit_records DROP CONSTRAINT interrupted");
        await DoAsync(scene.Server, "revoke-all", "--yes");
        Assert.Equal(0L, await scene.CountAsync("devices"));
        Assert.Equal(HttpStatusCode.Created, (await scene.Server.EnrolAsync(await scene.Server.CreateCodeAsync("alice"))).Status);
    }

    /// <summary>A server with old data is started. What somebody uses afterwards is not old any more.</summary>
    [Fact]
    public async Task Cleanup_RemovesWhatIsFromBeforeTheStart_AndNobodyHasUsedSince()
    {
        AdjustableClock clock;
        string connection;
        Scene before;
        AdminPage old, used;
        await using (before = await SceneAsync(withMeetings: false))
        {
            (clock, connection) = (before.Clock, before.Connection);
            used = await AdminPage.SignInAsync(before.Server);
            old = new AdminPage(before.Server);
            await old.SignInAsync("root", AdminPage.Password);
            Guid talking = await CallAsync(before.Alice, before.Bob);
            await before.Bob.ActAsync(talking, "accept");
            await before.MakeReadyAsync(talking);
            await before.Server.CreateCodeAsync("alice");
            await before.Server.CreateCodeAsync("carol");
        }

        clock.Forward(TimeSpan.FromSeconds(5));
        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            RunningServer.WithoutBackgroundWork(builder);
        });
        clock.Forward(TimeSpan.FromSeconds(5));
        AdminPage page = new(server) { Cookie = used.Cookie };
        await server.CreateCodeAsync("carol"); // A new one in place of the old one.

        JsonElement found = (await page.GetAsync("recovery/cleanup")).Body;
        Assert.Equal("1 1 1 1 1", Counts(found));
        Assert.Contains("1 calls (1 with a meeting), 1 unused codes", await DoAsync(server, "cleanup"), StringComparison.Ordinal);
        Assert.Equal("1 1 1 1 1", Counts((await page.SendAsync(HttpMethod.Post, "recovery/cleanup")).Body));
        Assert.Equal("0 0 0 0 0", Counts((await page.SendAsync(HttpMethod.Post, "recovery/cleanup")).Body));

        Assert.Equal((0L, 1L, 1L, 3L, 3L, 1L), (
            await CountAsync("active_calls"), await CountAsync("codes"), await CountAsync("admin_sessions"), await CountAsync("users"), await CountAsync("devices"), await CountAsync("calls")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await new AdminPage(server) { Cookie = old.Cookie }.GetAsync("session")).Status);
        Device alice = before.Alice with { Server = server };
        Assert.Equal(HttpStatusCode.OK, (await alice.CallAsync(before.Bob)).Status);
        Assert.Equal("0 0 0 0 0", Counts((await page.SendAsync(HttpMethod.Post, "recovery/cleanup")).Body));
        Assert.Equal("connecting", await alice.StateAsync());

        Task<long> CountAsync(string table) => PostgresServer.ReadAsync<long>(connection, $"SELECT count(*) FROM {table}");
        static string Counts(JsonElement answer) =>
            string.Join(' ', ((string[])["calls", "meetingsReady", "codes", "sessions", "requests"]).Select(name => answer.GetProperty(name).GetInt32()));
    }

    /// <summary>Codes sent by e-mail are leftovers too: counted before, removed and counted by the cleanup.</summary>
    [Fact]
    public async Task Cleanup_CountsCodesSentByEmail()
    {
        AdjustableClock clock;
        string connection;
        AdminPage used;
        await using (Scene before = await SceneAsync(withMeetings: false))
        {
            (clock, connection) = (before.Clock, before.Connection);
            used = await AdminPage.SignInAsync(before.Server);
            await AddEmailCodeAsync("alice", "confirm"); // Only one sent by e-mail.
            await AddEmailCodeAsync("bob", "signin");
            await before.Server.CreateCodeAsync("bob"); // Both kinds.
        }

        clock.Forward(TimeSpan.FromSeconds(5));
        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            RunningServer.WithoutBackgroundWork(builder);
        });
        clock.Forward(TimeSpan.FromSeconds(5));
        await AddEmailCodeAsync("carol", "confirm"); // After the start: it stays.
        AdminPage page = new(server) { Cookie = used.Cookie };

        Assert.Equal(3, (await page.GetAsync("recovery/cleanup")).Body.GetProperty("codes").GetInt32());
        Assert.Equal(3, (await page.SendAsync(HttpMethod.Post, "recovery/cleanup")).Body.GetProperty("codes").GetInt32());
        Assert.Equal(0, (await page.SendAsync(HttpMethod.Post, "recovery/cleanup")).Body.GetProperty("codes").GetInt32());
        Assert.Equal(0, (await page.GetAsync("recovery/cleanup")).Body.GetProperty("codes").GetInt32());
        Assert.Equal((0L, "carol"), (
            await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM codes"),
            await PostgresServer.ReadAsync<string>(connection, "SELECT string_agg(u.login_name, ' ') FROM email_codes e JOIN users u ON u.id = e.user_id")));

        Task AddEmailCodeAsync(string login, string purpose) => PostgresServer.ExecuteAsync(connection, $"""
            INSERT INTO email_codes (code_hash, user_id, purpose, email, created_at, expires_at)
            SELECT decode(md5(random()::text), 'hex'), id, '{purpose}', '{login}@example.com', '{clock.GetUtcNow():O}', '{clock.GetUtcNow().AddMinutes(10):O}'
            FROM users WHERE login_name = '{login}'
            """);
    }

    [Fact]
    public async Task NewKeys_EndNoCall_AndNobodyIsSignedOut()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection = scene.Server.Services
            .GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
        protection.CreateProtector("test").Protect("x"u8.ToArray()); // as a push subscription would
        string keys = await PostgresServer.ReadAsync<string>(scene.Connection, "SELECT string_agg(xml, '') FROM data_protection_keys");
        Assert.Contains("--yes", (await scene.Server.CommandAsync("keys", "renew")).Error, StringComparison.Ordinal);
        Assert.Equal("New keys are in use.", await DoAsync(scene.Server, "keys", "renew", "--yes"));
        Assert.Equal("ready", await scene.StoredStateAsync(call));
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "join")).Status);
        protection.CreateProtector("test").Protect("x"u8.ToArray());
        string renewed = await PostgresServer.ReadAsync<string>(scene.Connection, "SELECT string_agg(xml, '') FROM data_protection_keys");
        Assert.DoesNotContain(renewed, keys, StringComparison.Ordinal);
    }

    /// <summary>Whatever an administrator changes is recorded, or it does not happen.</summary>
    [Fact]
    public async Task WithoutAnAuditRecord_NothingChanges()
    {
        await using Scene scene = await SceneAsync(withMeetings: false);
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        await scene.Server.CreateCodeAsync("alice");
        await CallAsync(scene.Alice, scene.Bob);
        string alice = $"users/{scene.Alice.User}";
        await PostgresServer.ExecuteAsync(scene.Connection, $"INSERT INTO pictures (user_id, type, content) VALUES ('{scene.Alice.User}', 'image/png', 'x')");
        Assert.Equal(0, (await scene.Server.CommandAsync("invitation", "create")).ExitCode);
        Guid invitation = await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT id FROM invitations");
        await scene.Server.Services.GetRequiredService<Meety.Nexus.Server.Messaging.AttachmentStore>().CheckAsync(TestContext.Current.CancellationToken);
        (HttpMethod Method, string Path, object? Content)[] changes =
        [
            (HttpMethod.Post, "invitations", new { note = "Dave" }),
            (HttpMethod.Delete, $"invitations/{invitation}", null),
            (HttpMethod.Post, "users", new { loginName = "dave" }),
            (HttpMethod.Patch, alice, new { displayName = "A" }),
            (HttpMethod.Patch, alice, new { disabled = true }),
            (HttpMethod.Delete, alice, null),
            (HttpMethod.Post, $"{alice}/code", null),
            (HttpMethod.Delete, $"{alice}/code", null),
            (HttpMethod.Delete, $"{alice}/devices", null),
            (HttpMethod.Delete, $"{alice}/devices/{await PostgresServer.ReadAsync<Guid>(scene.Connection, $"SELECT id FROM devices WHERE user_id = '{scene.Alice.User}'")}", null),
            (HttpMethod.Delete, $"{alice}/picture", null),
            (HttpMethod.Post, "recovery/revoke-all", null),
            (HttpMethod.Post, "recovery/cleanup", null),
            (HttpMethod.Post, "files/verify", new { lostOnly = false }),
            (HttpMethod.Post, "files/sweep", new { dryRun = false, force = true }),
            (HttpMethod.Post, "files/quarantine/restore", null),
            (HttpMethod.Post, "files/quarantine/empty", null),
            (HttpMethod.Put, "settings", new { newUsersRemovePhotoLocation = false }),
            (HttpMethod.Post, "session/confirmation", new { password = AdminPage.Password }),
            (HttpMethod.Put, "me/password", new { password = "another long password" }),
            (HttpMethod.Post, "session", new { name = "root", password = AdminPage.Password }),
        ];

        await PostgresServer.ExecuteAsync(scene.Connection, "ALTER TABLE audit_records ADD CONSTRAINT full_disk CHECK (false) NOT VALID");
        string before = await EverythingAsync();
        foreach ((HttpMethod method, string path, object? content) in changes)
        {
            Assert.Equal((method, path, HttpStatusCode.InternalServerError), (method, path, (await page.SendAsync(method, path, content)).Status));
            Assert.Equal(before, await EverythingAsync());
        }

        foreach (string[] command in (string[][])[["admin", "create", "eve"], ["admin", "reset", "root"], ["admin", "remove", "root"], ["keys", "renew", "--yes"]])
        {
            Assert.NotEqual(0, (await scene.Server.CommandAsync(command)).ExitCode);
            Assert.Equal(before, await EverythingAsync());
        }

        // The list above is complete: signing out needs no record to take effect, setting up is like signing in,
        // and a test mail changes nothing.
        string[] described = [.. scene.Server.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith("/admin/", StringComparison.Ordinal))
            .Where(endpoint => !endpoint.Metadata.GetRequiredMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods.Contains("GET"))
            .Select(endpoint => endpoint.RoutePattern.RawText!)];
        Assert.Equal(changes.Length - 1 + 4 + 3, described.Length);

        Task<string> EverythingAsync() => PostgresServer.ReadAsync<string>(scene.Connection, """
            SELECT string_agg(query_to_xml(format('SELECT * FROM %I ORDER BY 1', tablename), true, true, '')::text, '' ORDER BY tablename)
            FROM pg_tables WHERE schemaname = 'public' AND tablename NOT IN ('instances', 'change_results')
            """)!;
    }

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();

    private static async Task<string> DoAsync(RunningServer server, params string[] command)
    {
        (int exitCode, string output, string error) = await server.CommandAsync(command);
        Assert.Equal((0, string.Empty), (exitCode, error));
        return output.Trim();
    }

    private static async Task<Guid> CallAsync(Device caller, Device called) =>
        (await caller.CallAsync(called)).Body.GetProperty("call").GetProperty("id").GetGuid();

    private static async Task<Guid> ReadyAsync(Scene scene)
    {
        Guid call = await CallAsync(scene.Alice, scene.Bob);
        await scene.Bob.ActAsync(call, "accept");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await scene.Alice.StateAsync(call) is not "ready")
        {
            await Task.Delay(20, limit.Token);
        }

        return call;
    }

    private void AnswerAsMeety() => _meety.Answer = context => (context.Request.Method, context.Request.Path.Value) switch
    {
        ("GET", "/system/component-identity") => context.Response.WriteAsJsonAsync(new { name = "Meety", version = _meetyVersion }, Cancelled),
        ("GET", "/integration/openapi/v1.json") => context.Response.WriteAsJsonAsync(new { openapi = "3.1.1" }, Cancelled),
        ("GET", _) => FakeMeety.Problem(StatusCodes.Status404NotFound, null)(context),
        _ => _meety.CreateAsync(context),
    };

    private async Task<Scene> SceneAsync(bool withMeetings = true) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), withMeetings ? _meety.Configure : RunningServer.WithoutBackgroundWork);
}
