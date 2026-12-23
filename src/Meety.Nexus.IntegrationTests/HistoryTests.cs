using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The list of calls that are over: what each person sees in it, and how it is cleared.</summary>
public sealed class HistoryTests(PostgresServer postgres)
{
    [Fact]
    public async Task EachPersonSeesTheirSide_NewestFirst_AndWhatTheyMissed()
    {
        await using Scene scene = await SceneAsync();
        await EndAsync(scene, "decline");
        await EndAsync(scene, "cancel");
        Guid accepted = await CallAsync(scene);
        await scene.Bob.ActAsync(accepted, "accept");
        await scene.Alice.ActAsync(accepted, "cancel"); // Bob has answered it, so he has not missed it.
        await CallAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(21));
        Guid unanswered = await CallAsync(scene);
        await scene.Bob.ActAsync(unanswered, "ringing");
        scene.Clock.Forward(TimeSpan.FromSeconds(46));
        Guid going = await CallAsync(scene, "video");
        await scene.Bob.ActAsync(going, "accept");
        await scene.Carol.CallAsync(scene.Bob); // busy
        await scene.MakeReadyAsync(going);
        Assert.DoesNotContain(going, Ids(await HistoryAsync(scene.Bob))); // Not over yet.
        await scene.Alice.ActAsync(going, "hang-up");

        // The busy one is newer than the call that kept Bob busy.
        Assert.Equal(
            ["Carol Dahl recipient busy True", "Alice Ahl recipient ended False", "Alice Ahl recipient missed True", "Alice Ahl recipient unavailable True",
                "Alice Ahl recipient cancelled False", "Alice Ahl recipient cancelled True", "Alice Ahl recipient declined False"],
            Lines(await HistoryAsync(scene.Bob)));
        Assert.Equal(
            ["Carol Dahl recipient busy True", "Alice Ahl recipient missed True", "Alice Ahl recipient unavailable True", "Alice Ahl recipient cancelled True"],
            Lines(await HistoryAsync(scene.Bob, "?missed=true")));
        Assert.Equal(
            ["ended", "missed", "unavailable", "cancelled", "cancelled", "declined"],
            Calls(await HistoryAsync(scene.Alice)).Select(call => call.GetProperty("state").GetString()));
        Assert.Empty(Calls(await HistoryAsync(scene.Alice, "?missed=true")));
        Assert.Equal(["Bob Berg caller busy False"], Lines(await HistoryAsync(scene.Carol)));

        JsonElement newest = Calls(await HistoryAsync(scene.Alice))[0];
        Assert.Equal((going, "video", scene.Bob.User), (
            newest.GetProperty("id").GetGuid(), newest.GetProperty("type").GetString(), newest.GetProperty("otherUser").GetProperty("id").GetGuid()));
        Assert.Equal(
            await PostgresServer.ReadAsync<DateTime>(scene.Connection, $"SELECT created_at FROM calls WHERE id = '{going}'"),
            newest.GetProperty("startedAt").GetDateTimeOffset().UtcDateTime);
    }

    [Fact]
    public async Task OlderCalls_ComeInPages_WithoutGapsAlsoAtTheSameMoment()
    {
        await using Scene scene = await SceneAsync();
        await AddAsync(scene, 120, "now() - (n / 10) * interval '1 minute'"); // Ten at a time.
        List<Guid> seen = [];
        string query = "?";
        for (int page = 1; ; page++)
        {
            JsonElement answer = await HistoryAsync(scene.Alice, query);
            seen.AddRange(Ids(answer));
            Assert.Equal(page < 3, answer.GetProperty("more").GetBoolean());
            if (page == 3)
            {
                break;
            }

            Assert.Equal(50 * page, seen.Count);
            query = $"?before={seen[^1]}";
        }

        Assert.Equal(120, seen.Distinct().Count());

        // A call of others says nothing, also if one's own calls are older.
        await PostgresServer.ExecuteAsync(scene.Connection, $"UPDATE calls SET caller_id = '{scene.Carol.User}' WHERE id = '{seen[^1]}'");
        Assert.Single(Calls(await HistoryAsync(scene.Carol)));
        foreach (Device nobodys in (Device[])[scene.Carol, scene.Alice])
        {
            Guid unknown = nobodys == scene.Carol ? seen[0] : Guid.NewGuid();
            Assert.Empty(Calls(await HistoryAsync(nobodys, $"?before={unknown}")));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Alice.GetAsync("/api/v1/calls?before=x")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Server.SendAsync(HttpMethod.Get, "/api/v1/calls")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Server.SendAsync(HttpMethod.Delete, "/api/v1/calls")).Status);
    }

    [Fact]
    public async Task Clearing_EmptiesTheOwnHistoryOnly_AndTellsTheOwnDevices()
    {
        await using Scene scene = await SceneAsync();
        await EndAsync(scene, "decline");
        await scene.Carol.ActAsync((await scene.Carol.CallAsync(scene.Alice)).Body.GetProperty("call").GetProperty("id").GetGuid(), "cancel");
        Guid going = await CallAsync(scene);
        await using Listener phone = await (await scene.SecondDeviceAsync("alice", scene.Alice)).ListenAsync();
        (long alice, long bob) = (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync());

        Accounts.Answer cleared = await ClearAsync(scene.Alice);
        Assert.Equal((HttpStatusCode.OK, alice + 1), (cleared.Status, cleared.Body.GetProperty("revision").GetInt64()));
        Assert.Equal(going, cleared.Body.GetProperty("current").GetProperty("id").GetGuid());
        await phone.UntilRevisionAsync(alice + 1);
        Assert.Empty(Calls(await HistoryAsync(scene.Alice)));
        Assert.Empty(Calls(await HistoryAsync(scene.Alice, "?missed=true")));
        Assert.Single(Calls(await HistoryAsync(scene.Bob)));
        Assert.Single(Calls(await HistoryAsync(scene.Carol)));
        Assert.Equal(bob, await scene.Bob.RevisionAsync());

        // Nothing to clear is no change. The call that went on comes into the history later.
        Assert.Equal(alice + 1, (await ClearAsync(scene.Alice)).Body.GetProperty("revision").GetInt64());
        await scene.Alice.ActAsync(going, "cancel");
        Assert.Equal([going], Ids(await HistoryAsync(scene.Alice)));
        Assert.Equal(2, Calls(await HistoryAsync(scene.Bob)).Count);
    }

    [Fact]
    public async Task MissedCalls_AreNew_UntilTheUserHasSeenThem()
    {
        await using Scene scene = await SceneAsync();
        await using Listener phone = await (await scene.SecondDeviceAsync("bob", scene.Bob)).ListenAsync();
        await EndAsync(scene, "decline");
        await EndAsync(scene, "cancel");
        await EndAsync(scene, "cancel");
        Assert.Equal(0, (await HistoryAsync(scene.Alice)).GetProperty("newMissed").GetInt32());
        JsonElement seen = await HistoryAsync(scene.Bob);
        Assert.Equal(2, seen.GetProperty("newMissed").GetInt32());
        Assert.Equal([true, true, false], Calls(seen).Select(call => call.GetProperty("new").GetBoolean()));

        // One more came before the first device could say so.
        await EndAsync(scene, "cancel");
        Accounts.Answer late = await SeenAsync(scene.Bob, seen);
        Assert.Equal((HttpStatusCode.Conflict, Problems.HistoryChanged), (late.Status, late.Type));
        seen = await HistoryAsync(scene.Bob);
        Assert.Equal((3, late.Body.GetProperty("revision").GetInt64()), (seen.GetProperty("newMissed").GetInt32(), seen.GetProperty("revision").GetInt64()));

        Accounts.Answer done = await SeenAsync(scene.Bob, seen);
        Assert.Equal(HttpStatusCode.OK, done.Status);
        await phone.UntilRevisionAsync(seen.GetProperty("revision").GetInt64() + 1);
        seen = await HistoryAsync(scene.Bob);
        Assert.Equal((0, 4), (seen.GetProperty("newMissed").GetInt32(), Calls(seen).Count));
        Assert.DoesNotContain(Calls(seen), call => call.GetProperty("new").GetBoolean());
        Assert.Equal(3, Calls(seen).Count(call => call.GetProperty("missed").GetBoolean()));

        // Again: no change, so that two devices do not keep each other busy.
        Assert.Equal(seen.GetProperty("revision").GetInt64(), (await SeenAsync(scene.Bob, seen)).Body.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Bob.PostAsync("/api/v1/calls/seen", new { })).Status);
    }

    [Fact]
    public async Task Clearing_WhatTheUserHasNotSeen_IsRefused()
    {
        await using Scene scene = await SceneAsync();
        await EndAsync(scene, "cancel");
        long seen = (await HistoryAsync(scene.Bob)).GetProperty("revision").GetInt64();
        Guid missed = await EndAsync(scene, "cancel");
        Accounts.Answer refused = await ClearAsync(scene.Bob, $"?revision={seen}");
        Assert.Equal((HttpStatusCode.Conflict, Problems.HistoryChanged), (refused.Status, refused.Type));
        Assert.Equal(missed, Ids(await HistoryAsync(scene.Bob)).First());
        Assert.Equal(HttpStatusCode.OK, (await ClearAsync(scene.Bob, $"?revision={refused.Body.GetProperty("revision")}")).Status);
        JsonElement empty = await HistoryAsync(scene.Bob);
        Assert.Equal((0, 0), (Calls(empty).Count, empty.GetProperty("newMissed").GetInt32()));
    }

    [Fact]
    public async Task RemovedUser_LeavesCallsWithoutAName_AndADisabledOneCannotBeCalled()
    {
        await using Scene scene = await SceneAsync();
        Guid declined = await EndAsync(scene, "decline");
        Guid withCarol = (await scene.Carol.CallAsync(scene.Alice)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Carol.ActAsync(withCarol, "cancel");
        Assert.All(Calls(await HistoryAsync(scene.Alice)), call => Assert.True(call.GetProperty("canCall").GetBoolean()));

        await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE users SET disabled = true WHERE login_key = 'carol'");
        Assert.Equal(1, await PostgresServer.ExecuteAsync(scene.Connection, "DELETE FROM users WHERE login_key = 'bob'"));
        List<JsonElement> calls = Calls(await HistoryAsync(scene.Alice));
        Assert.Equal([withCarol, declined], calls.Select(call => call.GetProperty("id").GetGuid()));
        Assert.All(calls, call => Assert.False(call.GetProperty("canCall").GetBoolean()));
        Assert.Equal("Carol Dahl", calls[0].GetProperty("otherUser").GetProperty("displayName").GetString());
        Assert.Equal((JsonValueKind.Null, "caller", "declined"), (
            calls[1].GetProperty("otherUser").ValueKind, calls[1].GetProperty("role").GetString(), calls[1].GetProperty("state").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Alice.GetAsync($"/api/v1/calls/{declined}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(withCarol, "hang-up")).Status);

        // Nobody else sees the call with the removed user any more.
        await ClearAsync(scene.Alice);
        scene.Clock.Forward(TimeSpan.FromMinutes(11));
        Assert.Equal(1, await scene.Server.Services.GetRequiredService<CallService>().DeleteOldAsync(TestContext.Current.CancellationToken));
        Assert.Equal(withCarol, await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT id FROM calls WHERE caller_id IS NOT NULL"));
    }

    [Fact]
    public async Task UserInACall_CannotBeRemovedBeforeItIsOver()
    {
        await using Scene scene = await SceneAsync();
        await CallAsync(scene);
        PostgresException refused = await Assert.ThrowsAsync<PostgresException>(
            () => PostgresServer.ExecuteAsync(scene.Connection, "DELETE FROM users WHERE login_key = 'bob'"));
        Assert.Equal("ck_calls_open_with_both", refused.ConstraintName);
        Assert.Equal("connecting", await scene.Alice.StateAsync());
    }

    [Fact]
    public async Task Cleanup_DeletesWhatBothHaveCleared_AndWhatIsTooOld()
    {
        await using Scene scene = await SceneAsync();
        CallService calls = scene.Server.Services.GetRequiredService<CallService>();
        Guid request = Guid.NewGuid();
        Guid both = (await scene.Alice.CallAsync(scene.Bob, request: request)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(both, "decline");
        await ClearAsync(scene.Bob);
        await ClearAsync(scene.Alice);
        Guid one = await EndAsync(scene, "decline");
        await ClearAsync(scene.Alice);

        // A start that is repeated still finds its call, instead of calling once more.
        Assert.Equal(0, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        Assert.Equal(both, (await scene.Alice.CallAsync(scene.Bob, request: request)).Body.GetProperty("call").GetProperty("id").GetGuid());
        scene.Clock.Forward(TimeSpan.FromMinutes(11));
        Assert.Equal(1, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        Assert.Equal([one], Ids(await HistoryAsync(scene.Bob)));

        // It still counts for a week, but nobody can see any more who talked to whom.
        Assert.Equal((2L, 1L), (await scene.CountAsync("calls"), await scene.CountAsync("start_requests")));
        Assert.Equal(both, await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT id FROM calls WHERE caller_id IS NULL AND recipient_id IS NULL"));
        scene.Clock.Forward(TimeSpan.FromDays(7));
        Assert.Equal(0, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await scene.CountAsync("calls"));

        scene.Clock.Forward(TimeSpan.FromDays(22.9));
        Guid going = await CallAsync(scene);
        Assert.Equal(0, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        scene.Clock.Forward(TimeSpan.FromDays(0.1));
        Assert.Equal(1, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await scene.CountAsync("calls"));
        Assert.Equal("unavailable", await scene.Alice.StateAsync(going));
    }

    /// <summary>A forgotten call changes what both people see: their clients are told at once.</summary>
    [Fact]
    public async Task ForgottenCalls_AreToldToTheirPeople()
    {
        await using Scene scene = await SceneAsync();
        CallService calls = scene.Server.Services.GetRequiredService<CallService>();
        await EndAsync(scene, "cancel"); // Missed by Bob.
        Assert.Equal(1, (await HistoryAsync(scene.Bob)).GetProperty("newMissed").GetInt32());
        (long alice, long bob, long carol) = (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync(), await scene.Carol.RevisionAsync());
        await using Listener listening = await scene.Bob.ListenAsync();

        scene.Clock.Forward(TimeSpan.FromDays(31));
        Assert.Equal(1, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        await listening.UntilRevisionAsync(bob + 1);
        Assert.Equal((alice + 1, bob + 1, carol), (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync(), await scene.Carol.RevisionAsync()));
        Assert.Equal(0, (await HistoryAsync(scene.Bob)).GetProperty("newMissed").GetInt32());
        Assert.Equal(0, await calls.DeleteOldAsync(TestContext.Current.CancellationToken));
        Assert.Equal(bob + 1, await scene.Bob.RevisionAsync());
    }

    /// <summary>Who sees a user in the history is told when an administrator changes what they see of them.</summary>
    [Fact]
    public async Task OthersAreTold_WhenTheLoginOrTheStateOfAUserChanges()
    {
        await using Scene scene = await SceneAsync();
        await EndAsync(scene, "cancel"); // Alice in Bob's history.
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        string path = $"users/{scene.Alice.User}";
        await using Listener listening = await scene.Bob.ListenAsync();
        long carol = await scene.Carol.RevisionAsync();

        foreach (object change in (object[])[new { loginName = "alicia" }, new { disabled = true }, new { disabled = false }])
        {
            long bob = await scene.Bob.RevisionAsync();
            Assert.Equal(HttpStatusCode.OK, (await page.SendAsync(HttpMethod.Patch, path, change)).Status);
            await listening.UntilRevisionAsync(bob + 1);
        }

        JsonElement call = Calls(await HistoryAsync(scene.Bob))[0];
        Assert.True(call.GetProperty("canCall").GetBoolean());
        Assert.Equal(carol, await scene.Carol.RevisionAsync()); // Has nothing to do with Alice.
    }

    [Fact]
    public async Task Cleanup_HappensByItself()
    {
        await using Scene scene = await SceneAsync(withTimer: true);
        await EndAsync(scene, "decline");
        scene.Clock.Forward(TimeSpan.FromDays(31));
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await scene.CountAsync("calls") > 0)
        {
            await Task.Delay(50, limit.Token);
        }
    }

    private static async Task<Guid> CallAsync(Scene scene, string type = "audio") =>
        (await scene.Alice.CallAsync(scene.Bob, type)).Body.GetProperty("call").GetProperty("id").GetGuid();

    private static async Task<Guid> EndAsync(Scene scene, string action)
    {
        Guid id = await CallAsync(scene);
        Assert.Equal(HttpStatusCode.OK, (await (action == "cancel" ? scene.Alice : scene.Bob).ActAsync(id, action)).Status);
        return id;
    }

    private static Task<int> AddAsync(Scene scene, int count, string at) => PostgresServer.ExecuteAsync(scene.Connection, $"""
        INSERT INTO calls (id, type, caller_id, recipient_id, state, version, created_at, ended_at)
        SELECT gen_random_uuid(), 'audio', '{scene.Alice.User}', '{scene.Bob.User}', 'declined', 2, {at}, {at} FROM generate_series(1, {count}) AS n
        """);

    private static async Task<JsonElement> HistoryAsync(Device device, string query = "")
    {
        Accounts.Answer answer = await device.GetAsync($"/api/v1/calls{query}");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Body;
    }

    private static Task<Accounts.Answer> ClearAsync(Device device, string query = "") =>
        device.Server.SendAsync(HttpMethod.Delete, $"/api/v1/calls{query}", token: device.Token);

    private static Task<Accounts.Answer> SeenAsync(Device device, JsonElement history) =>
        device.PostAsync("/api/v1/calls/seen", new { revision = history.GetProperty("revision").GetInt64() });

    private static List<JsonElement> Calls(JsonElement history) => [.. history.GetProperty("calls").EnumerateArray()];

    private static IEnumerable<Guid> Ids(JsonElement history) => Calls(history).Select(call => call.GetProperty("id").GetGuid());

    private static IEnumerable<string> Lines(JsonElement history) => Calls(history).Select(call =>
        $"{call.GetProperty("otherUser").GetProperty("displayName")} {call.GetProperty("role")} {call.GetProperty("state")} {call.GetProperty("missed").GetBoolean()}");

    private async Task<Scene> SceneAsync(bool withTimer = false) => await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        RunningServer.Without(builder, withTimer ? [typeof(MeetingWorker)] : [typeof(DeadlineTimer), typeof(CallUpkeep), typeof(MeetingWorker)]));
}
