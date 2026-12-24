using System.Collections.Concurrent;
using System.Net;
using Meety.Nexus.Server.Meetings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>A call ends when one of the two does not come or does not come back, and every end of a call ends its
/// meeting, also after a restart. The clock of the scene stands for the time that passes.</summary>
public sealed class CallInStepTests(PostgresServer postgres) : IAsyncLifetime
{
    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task OneLeavesForTheAbsencePeriod_TheCallEndsAbsent_AndItsMeetingIsEnded()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await JoinedAsync(scene);
        string occurrence = _meety.Meetings[Reference(call)];
        _meety.Present(call, "caller", "recipient");
        await ReadAsync(scene);
        _meety.Present(call, "caller");
        await ReadAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(59));
        await ReadAsync(scene);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));

        scene.Clock.Forward(TimeSpan.FromSeconds(2));
        await EndedAsync(scene, call, "absent");
        await scene.Server.UntilAsync(() => !_meety.Ends.IsEmpty);
        Assert.Equal($"DELETE /integration/v1/meetings/{Reference(call)}?occurrence={occurrence} Bearer {FakeMeety.Key} []", Assert.Single(_meety.Ends));
    }

    [Fact]
    public async Task OneComesBackWithinTheAbsencePeriod_TheCallGoesOn()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await JoinedAsync(scene);
        _meety.Present(call, "caller", "recipient");
        await ReadAsync(scene);
        _meety.Present(call, "recipient");
        await ReadAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(30));
        _meety.Present(call, "caller", "recipient", "recipient"); // back, and on a second device
        await ReadAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(40));
        await ReadAsync(scene, 3);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
        Assert.Empty(_meety.Ends);
    }

    [Fact]
    public async Task OnlyOneComes_TheCallEndsAbsent_AfterTheAllowance()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "join")).Status);
        _meety.Present(call, "caller");
        await ReadAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(100));
        await ReadAsync(scene);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
        scene.Clock.Forward(TimeSpan.FromSeconds(21));
        await EndedAsync(scene, call, "absent");
    }

    /// <summary>Meety ends a meeting that nobody enters, or that everybody has left, by itself.</summary>
    [Fact]
    public async Task NobodyIsThere_NexusEndsNothing()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await JoinedAsync(scene);
        _meety.Present(call, "caller", "recipient");
        await ReadAsync(scene);
        _meety.Present(call);
        scene.Clock.Forward(TimeSpan.FromMinutes(10));
        await ReadAsync(scene, 3);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
    }

    [Fact]
    public async Task MeetyCannotAnswerAtTheDeadline_NobodyIsAbsent_UntilItAnswers()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        await scene.Alice.ActAsync(call, "join");
        _meety.Present(call, "caller");
        await ReadAsync(scene);
        _meety.AnswerQuestion = FakeMeety.Problem(503, "urn:meety:server-busy");
        await ReadAsync(scene); // No clear answer is on its way any more.
        scene.Clock.Forward(TimeSpan.FromSeconds(121));
        await ReadAsync(scene, 3);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));

        _meety.AnswerQuestion = null;
        await EndedAsync(scene, call, "absent");
    }

    [Fact]
    public async Task HangingUp_EndsTheMeeting_AlsoWhenNexusRestartsBeforeMeetyHasDoneIt()
    {
        _meety.AnswerEnd = FakeMeety.Problem(503, "urn:meety:media-unavailable");
        string connection = await postgres.CreateDatabaseAsync();
        Guid call;
        await using (Scene scene = await SceneAsync(connection))
        {
            call = await JoinedAsync(scene);
            Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, "hang-up")).Status);
            await scene.Server.UntilAsync(() => !_meety.Ends.IsEmpty);
            Assert.Equal(1L, await scene.CountAsync("meeting_ends"));
            Assert.Contains(_logs, line => line.StartsWith("Warning Meety did not end", StringComparison.Ordinal));
        }

        _meety.AnswerEnd = null;
        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: Configure);
        await server.UntilAsync(async () => await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM meeting_ends") == 0);
        Assert.True(_meety.Ended.ContainsKey(Reference(call)));
        Assert.All(_meety.Ends, end => Assert.StartsWith($"DELETE /integration/v1/meetings/{Reference(call)}?occurrence=o_", end, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TimeLimit_EndsTheCallAndItsMeeting()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        scene.Clock.Forward(TimeSpan.FromHours(4));
        await EndedAsync(scene, call, "timeLimit");
        await scene.Server.UntilAsync(() => _meety.Ended.ContainsKey(Reference(call)));
    }

    [Fact]
    public async Task TimeLimitSwitchedOff_TheCallHasNoDeadline_AndMeetysLimitApplies()
    {
        await using Scene scene = await SceneAsync(readyMinutes: 0);
        Guid call = await ReadyAsync(scene);
        Assert.DoesNotContain("maxDurationMinutes", Assert.Single(_meety.Requests), StringComparison.Ordinal);
        scene.Clock.Forward(TimeSpan.FromHours(30));
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
    }

    /// <summary>The call is over before Meety's answer comes: nobody may be left with a meeting.</summary>
    [Fact]
    public async Task MeetingThatComesTooLate_IsEnded()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(call, "accept");
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        await scene.Alice.ActAsync(call, "cancel");
        release.SetResult();
        await scene.Server.UntilAsync(() => _meety.Ended.ContainsKey(Reference(call)));
    }

    private static string Reference(Guid call) => $"call:{call:N}";

    private static async Task<Guid> ReadyAsync(Scene scene)
    {
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, "accept")).Status);
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) is "ready");
        return call;
    }

    /// <summary>Both have their admission, so Nexus knows them in the meeting's status.</summary>
    private static async Task<Guid> JoinedAsync(Scene scene)
    {
        Guid call = await ReadyAsync(scene);
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "join")).Status);
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, "join")).Status);
        return call;
    }

    /// <summary>Until Meety has been asked about meetings some more times.</summary>
    private async Task ReadAsync(Scene scene, int more = 2)
    {
        int before = _meety.Questions.Count;
        await scene.Server.UntilAsync(() => _meety.Questions.Count >= before + more);
    }

    private static async Task EndedAsync(Scene scene, Guid call, string reason)
    {
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) is "ended");
        Assert.Equal(reason, (await scene.Alice.GetAsync($"/api/v1/calls/{call}")).Body.GetProperty("call").GetProperty("endReason").GetString());
    }

    private async Task<Scene> SceneAsync(string? connection = null, int readyMinutes = 240) =>
        await Scene.CreateAsync(connection ?? await postgres.CreateDatabaseAsync(), builder =>
        {
            Configure(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Calls:ReadyMinutes", $"{readyMinutes}")]);
        });

    private void Configure(WebApplicationBuilder builder)
    {
        _meety.Configure(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
        builder.Services.AddSingleton(new WatchTimes { Between = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(100) });
        builder.Services.AddSingleton(new MeetingEndTimes { Round = TimeSpan.FromMilliseconds(200), Retry = TimeSpan.FromMilliseconds(200) });
        builder.Logging.AddProvider(new LogCollector(_logs));
    }
}
