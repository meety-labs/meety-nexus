using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What the operator does with users, here on the command line.</summary>
public sealed class UserAdministrationTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DisabledAndEnabledAgain_NeitherCodeNorDevicesComeBack()
    {
        await using Scene scene = await SceneAsync();
        await using Listener stream = await scene.Alice.ListenAsync();
        string code = await scene.Server.CreateCodeAsync("alice");

        Assert.Equal("Disabled alice. All devices are signed out.", await DoAsync(scene, "user", "disable", "Alice"));
        await UntilClosedAsync(stream);
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Alice.GetAsync("/api/v1/me")).Status);
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(code)).Type);
        Assert.Equal("This user is disabled.", await FailAsync(scene, "code", "create", "alice"));
        Assert.Contains("(disabled)", await DoAsync(scene, "user", "list", "ali"), StringComparison.Ordinal);

        await DoAsync(scene, "user", "enable", "alice");
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Alice.GetAsync("/api/v1/me")).Status);
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(code)).Type);
        Assert.Equal(HttpStatusCode.Created, (await scene.Server.EnrolAsync(await scene.Server.CreateCodeAsync("alice"))).Status);
    }

    /// <param name="situation">What is going on when Alice is disabled or deleted.</param>
    /// <param name="outcome">How the call ends for the other person.</param>
    [Theory]
    [InlineData("she calls", "cancelled")]
    [InlineData("she is called", "declined")]
    [InlineData("she has accepted", "cancelled")]
    [InlineData("they talk", "ended")]
    public async Task CallOfADisabledOrDeletedUser_EndsAsIfTheyHadEndedIt(string situation, string outcome)
    {
        foreach (string command in (string[])["disable", "delete"])
        {
            await using Scene scene = await SceneAsync();
            (Device caller, Device called) = situation is "she calls" ? (scene.Alice, scene.Bob) : (scene.Bob, scene.Alice);
            Guid call = (await caller.CallAsync(called)).Body.GetProperty("call").GetProperty("id").GetGuid();
            if (situation is "she has accepted" or "they talk")
            {
                await called.ActAsync(call, "accept");
            }

            if (situation is "they talk")
            {
                await scene.MakeReadyAsync(call);
            }

            await using Listener bob = await scene.Bob.ListenAsync();
            long before = await scene.Bob.RevisionAsync();
            await DoAsync(scene, ["user", command, "alice", .. command is "delete" ? ["--yes"] : Array.Empty<string>()]);
            await bob.UntilRevisionAsync(before + 1);
            Assert.Null(await scene.Bob.StateAsync());
            Assert.Equal(outcome, await scene.StoredStateAsync(call));
            Assert.Equal(HttpStatusCode.OK, (await scene.Bob.CallAsync(scene.Carol)).Status); // He is free again.
        }
    }

    [Fact]
    public async Task DeletedUser_LeavesNoNameBehind()
    {
        await using Scene scene = await SceneAsync();
        Device zoe = await Scene.SignInAsync(scene.Server, "zoe.zebra", "Zoe Zebra");
        await scene.Server.CreateCodeAsync("zoe.zebra");
        Guid call = (await zoe.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await zoe.ActAsync(call, "cancel");
        await scene.Server.SendAsync(HttpMethod.Put, $"/api/v1/directory/{zoe.User}", token: scene.Carol.Token);
        await scene.Server.SendAsync(HttpMethod.Put, $"/api/v1/directory/{scene.Carol.User}", token: zoe.Token);
        await scene.Server.SendAsync(HttpMethod.Patch, "/api/v1/settings", new { settings = new { a = "Zoe Zebra" } }, zoe.Token);
        (long bob, long carol, long alice) = (await scene.Bob.RevisionAsync(), await scene.Carol.RevisionAsync(), await scene.Alice.RevisionAsync());

        Assert.Contains("--yes", await FailAsync(scene, "user", "delete", "zoe.zebra"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await zoe.GetAsync("/api/v1/me")).Status);
        Assert.Equal("Deleted zoe.zebra.", await DoAsync(scene, "user", "delete", "zoe.zebra", "--yes"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await zoe.GetAsync("/api/v1/me")).Status);
        Assert.Equal("There is no such user.", await FailAsync(scene, "user", "delete", "zoe.zebra", "--yes"));
        Assert.Equal((bob + 1, carol + 1, alice), (await scene.Bob.RevisionAsync(), await scene.Carol.RevisionAsync(), await scene.Alice.RevisionAsync()));
        JsonElement left = Assert.Single((await scene.Bob.GetAsync("/api/v1/calls")).Body.GetProperty("calls").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, left.GetProperty("otherUser").ValueKind);
        Assert.Empty((await scene.Carol.GetAsync("/api/v1/directory")).Body.GetProperty("users").EnumerateArray());

        string tables = await PostgresServer.ReadAsync<string>(scene.Connection,
            "SELECT string_agg(query_to_xml(format('SELECT * FROM %I', tablename), true, true, '')::text, '') FROM pg_tables WHERE schemaname = 'public'");
        Assert.Contains("Bob Berg", tables, StringComparison.Ordinal);
        Assert.DoesNotContain("zebra", tables, StringComparison.OrdinalIgnoreCase);

        // The ID stays only as the removed account itself, in the calls of others and in the record of what administrators did:
        // it says nothing without the user.
        string others = await PostgresServer.ReadAsync<string>(scene.Connection,
            "SELECT string_agg(query_to_xml(format('SELECT * FROM %I', tablename), true, true, '')::text, '') FROM pg_tables WHERE schemaname = 'public' AND tablename NOT IN ('audit_records', 'users', 'calls')");
        Assert.DoesNotContain(zoe.User.ToString(), others, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_ChangesNames_AndOthersAreTold()
    {
        await using Scene scene = await SceneAsync();
        await scene.Alice.CallAsync(scene.Bob);
        long bob = await scene.Bob.RevisionAsync();
        Assert.Equal("Now anna (Anna Ahl).", await DoAsync(scene, "user", "edit", "alice", "--login", "anna", "--name", "Anna Ahl"));
        Assert.Equal(bob + 1, await scene.Bob.RevisionAsync());
        Assert.Equal("Anna Ahl", (await scene.Bob.SituationAsync()).GetProperty("current").GetProperty("otherUser").GetProperty("displayName").GetString());
        Assert.Equal("Anna Ahl", (await scene.Alice.GetAsync("/api/v1/me")).Body.GetProperty("user").GetProperty("displayName").GetString()); // Still signed in.

        Assert.Equal("Now Anna (Anna Ahl).", await DoAsync(scene, "user", "edit", "anna", "--login", "Anna"));
        Assert.Equal("This login name is taken.", await FailAsync(scene, "user", "edit", "anna", "--login", "BOB"));
        Assert.Equal(Names.LoginNameRule, await FailAsync(scene, "user", "edit", "anna", "--login", "a b"));
        Assert.Contains("1 to 64", await FailAsync(scene, "user", "edit", "anna", "--name", " "), StringComparison.Ordinal);
        Assert.Equal("There is no such user.", await FailAsync(scene, "user", "edit", "alice", "--name", "X"));
    }

    [Fact]
    public async Task DevicesAndCodes_OfAUser()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        await using Listener connected = await phone.ListenAsync();
        string[] lines = (await DoAsync(scene, "device", "list", "alice")).Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("Phone", lines[0], StringComparison.Ordinal);
        Assert.Contains(", connected)", lines[0], StringComparison.Ordinal);
        Assert.Contains("last contact 20", lines[1], StringComparison.Ordinal);
        Assert.Contains("2 devices, 1 connected", await DoAsync(scene, "user", "list", "alice"), StringComparison.Ordinal);

        string id = lines[0].Split(' ')[0];
        Assert.Equal("There is no such device.", await FailAsync(scene, "device", "remove", "bob", id));
        await DoAsync(scene, "device", "remove", "alice", id);
        await UntilClosedAsync(connected);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), ((await phone.GetAsync("/api/v1/me")).Status, (await scene.Alice.GetAsync("/api/v1/me")).Status));

        string code = await scene.Server.CreateCodeAsync("alice");
        Assert.Contains("unused code", await DoAsync(scene, "user", "list", "alice"), StringComparison.Ordinal);
        await DoAsync(scene, "code", "withdraw", "alice");
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(code)).Type);

        code = await scene.Server.CreateCodeAsync("alice");
        Assert.Equal("Signed out 1 devices of alice.", await DoAsync(scene, "device", "remove", "alice", "--all"));
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(code)).Type);
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Alice.GetAsync("/api/v1/me")).Status);
    }

    [Fact]
    public async Task List_ShowsEverybodyPageByPage()
    {
        await using Scene scene = await SceneAsync();
        await PostgresServer.ExecuteAsync(scene.Connection,
            "INSERT INTO users (id, login_name, login_key, display_name, disabled, revision, settings_version, created_at) SELECT gen_random_uuid(), 'M' || n, 'm' || n, 'Many ' || n, false, 0, 0, now() FROM generate_series(1, 120) n");
        string[] lines = (await DoAsync(scene, "user", "list")).Split('\n');
        Assert.Equal((123, 123), (lines.Length, lines.Distinct().Count()));
        Assert.Equal(120, (await DoAsync(scene, "user", "list", "many")).Split('\n').Length);
    }

    /// <summary>Alice only has an open stream, Bob sends a request now and then, Carol does nothing.</summary>
    [Fact]
    public async Task UnusedDevices_StayByDefault_AndGoOnlyWithALimit()
    {
        foreach (string? limit in (string?[])[null, "30"])
        {
            await using Scene scene = await SceneAsync(("Nexus:Devices:RemoveAfterUnusedDays", limit));
            DeviceContacts devices = scene.Server.Services.GetRequiredService<DeviceContacts>();
            await using Listener alice = await scene.Alice.ListenAsync();
            string code = await scene.Server.CreateCodeAsync("carol");
            await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE devices SET last_contact_at = last_contact_at - interval '40 days'");

            // Everybody was away for long, perhaps because the server was. Nobody is removed now.
            await RoundAsync();
            scene.Clock.Forward(TimeSpan.FromHours(23));
            await RoundAsync();
            Assert.Equal(3L, await scene.CountAsync("devices"));

            await scene.Bob.GetAsync("/api/v1/me");
            scene.Clock.Forward(TimeSpan.FromMinutes(50)); // The code is still valid.
            await PostgresServer.ExecuteAsync(scene.Connection, $"UPDATE devices SET last_contact_at = now() - interval '40 days' WHERE user_id = '{scene.Carol.User}'");
            scene.Clock.Forward(TimeSpan.FromMinutes(limit is null ? 0 : 10));
            await RoundAsync();
            Assert.Equal(limit is null ? 3L : 2L, await scene.CountAsync("devices"));
            Assert.Equal(limit is null ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, (await scene.Carol.GetAsync("/api/v1/me")).Status);
            Assert.Equal(1L, await scene.CountAsync("codes")); // It was not her decision, so her code stays.
            Assert.NotEmpty(code);

            async Task RoundAsync()
            {
                await devices.WriteAsync(Cancelled);
                await devices.RemoveUnusedAsync(Cancelled);
            }
        }
    }

    [Fact]
    public async Task ExpiredCodes_AreDeleted()
    {
        await using Scene scene = await SceneAsync();
        DeviceContacts devices = scene.Server.Services.GetRequiredService<DeviceContacts>();
        await scene.Server.CreateCodeAsync("alice");
        scene.Clock.Forward(TimeSpan.FromHours(23));
        await scene.Server.CreateCodeAsync("bob");
        scene.Clock.Forward(TimeSpan.FromHours(1));
        await devices.DeleteExpiredCodesAsync(Cancelled);
        Assert.Equal(1L, await scene.CountAsync("codes"));
    }

    private static async Task UntilClosedAsync(Listener stream)
    {
        while (await stream.NextAsync() is not null)
        {
        }
    }

    private static async Task<string> DoAsync(Scene scene, params string[] command)
    {
        (int exitCode, string output, string error) = await scene.Server.CommandAsync(command);
        Assert.Equal((0, string.Empty), (exitCode, error));
        return output.Trim();
    }

    private static async Task<string> FailAsync(Scene scene, params string[] command)
    {
        (int exitCode, string output, string error) = await scene.Server.CommandAsync(command);
        Assert.Equal((1, string.Empty), (exitCode, output));
        return error.Trim();
    }

    private async Task<Scene> SceneAsync(params (string Key, string? Value)[] settings) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            RunningServer.WithoutBackgroundWork(builder);
            builder.Configuration.AddInMemoryCollection(
                [new("Nexus:Accounts:EnrolmentsPerMinute", "100"), .. settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value))]);
        });
}
