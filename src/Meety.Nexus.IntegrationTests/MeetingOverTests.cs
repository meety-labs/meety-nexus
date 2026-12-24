using System.Collections.Concurrent;
using System.Net;
using Meety.Nexus.Server.Meetings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>A call ends when its meeting is over, but not because Meety gives no clear answer.</summary>
public sealed class MeetingOverTests(PostgresServer postgres) : IAsyncLifetime
{
    private const string Unclear = "Warning Meety does not say whether a meeting is still running";

    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task MeetingIsOver_TheCallEndsForBoth_AndTheyAreFree()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await ReadyAsync(scene, scene.Alice, scene.Bob);
        await AskedAsync(scene, 2);
        Assert.Equal("ready", await scene.Alice.StateAsync(id));
        Assert.All(_meety.Questions, question => Assert.Equal($"GET /integration/v1/meetings/call:{id:N} Bearer {FakeMeety.Key} []", question));

        _meety.AnswerQuestion = FakeMeety.Running(false);
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(id) is "ended");
        Assert.Equal("ended", await scene.Bob.StateAsync(id));
        Assert.Equal("", await PostgresServer.ReadAsync<string>(scene.Connection, $"SELECT coalesce(meeting_occurrence, '') FROM calls WHERE id = '{id}'"));

        _meety.AnswerQuestion = null;
        await ReadyAsync(scene, scene.Bob, scene.Alice);
        Assert.DoesNotContain(_logs, line => line.Contains(FakeMeety.Admission, StringComparison.Ordinal) || line.Contains(FakeMeety.Key, StringComparison.Ordinal)
            || line.StartsWith(Unclear, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(503, "urn:meety:media-unavailable", null)]
    [InlineData(503, "urn:meety:server-busy", null)]
    [InlineData(500, null, null)]
    [InlineData(429, null, null)]
    [InlineData(401, "urn:meety:unauthorized", null)]
    [InlineData(404, "urn:meety:conference-not-found", null)]
    [InlineData(404, null, null)]
    [InlineData(302, null, null)]
    [InlineData(200, null, "{}")]
    [InlineData(200, null, "{\"state\":\"running\"}")]
    [InlineData(200, null, "{\"state\":\"running\",\"occurrence\":\"o_1\",\"connections\":{}}")]
    [InlineData(200, null, "{\"running\":\"false\"}")]
    [InlineData(200, null, "{\"running\":null}")]
    [InlineData(200, null, "[false]")]
    [InlineData(200, null, "<html>false</html>")]
    public async Task UnclearAnswer_ChangesNothing_AndIsLoggedOnce(int status, string? type, string? body)
    {
        _meety.AnswerQuestion = body is null ? FakeMeety.Problem(status, type, retryAfter: 1) : context => context.Response.WriteAsync(body);
        await using Scene scene = await SceneAsync();
        Guid id = await ReadyAsync(scene, scene.Alice, scene.Bob);
        await AskedAsync(scene, 4);
        Assert.Equal("ready", await scene.Alice.StateAsync(id));
        Assert.Contains($"(status {status}", Assert.Single(_logs, line => line.StartsWith(Unclear, StringComparison.Ordinal)), StringComparison.Ordinal);

        _meety.AnswerQuestion = FakeMeety.Running(false);
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(id) is "ended");
    }

    [Fact]
    public async Task MeetyIsAway_TheCallGoesOn()
    {
        _meety.AnswerQuestion = context =>
        {
            context.Abort();
            return Task.CompletedTask;
        };
        await using Scene scene = await SceneAsync();
        Guid id = await ReadyAsync(scene, scene.Alice, scene.Bob);
        await AskedAsync(scene, 4);
        Assert.Equal("ready", await scene.Alice.StateAsync(id));
        Assert.Contains("(no answer)", Assert.Single(_logs, line => line.StartsWith(Unclear, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownMeeting_DoesNotKeepOthersFromEnding()
    {
        string? ending = null;
        _meety.AnswerQuestion = context => (Volatile.Read(ref ending) is { } over && context.Request.Path.Value!.EndsWith(over, StringComparison.Ordinal)
            ? FakeMeety.Running(false) : FakeMeety.Problem(404, null))(context);
        await using Scene scene = await SceneAsync();
        Guid unknown = await ReadyAsync(scene, scene.Alice, scene.Bob);
        Device dora = await scene.SignInAsync("dora");
        Guid over = (await scene.Carol.CallAsync(dora)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Volatile.Write(ref ending, $"call:{over:N}");
        Assert.Equal(HttpStatusCode.OK, (await dora.ActAsync(over, "accept")).Status);
        await scene.Server.UntilAsync(async () => await dora.StateAsync(over) is "ended");
        Assert.Equal("ready", await scene.Alice.StateAsync(unknown));
    }

    [Fact]
    public async Task HangingUpDuringTheQuestion_IsWhatCounts()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.AnswerQuestion = async context =>
        {
            await release.Task;
            await FakeMeety.Running(false)(context);
        };
        await using Scene scene = await SceneAsync();
        Guid first = await ReadyAsync(scene, scene.Alice, scene.Bob);
        await AskedAsync(scene, 1);
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(first, "hang-up")).Status);
        Guid second = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        release.SetResult();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(("ended", "connecting"), (await scene.Alice.StateAsync(first), await scene.Alice.StateAsync(second)));
        Assert.DoesNotContain(_logs, line => line.StartsWith("Error", StringComparison.Ordinal) || line.Contains("It cannot be checked", StringComparison.Ordinal));
    }

    private static async Task<Guid> ReadyAsync(Scene scene, Device caller, Device recipient)
    {
        Guid id = (await caller.CallAsync(recipient)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await recipient.ActAsync(id, "accept")).Status);
        await scene.Server.UntilAsync(async () => await caller.StateAsync(id) is "ready" or "ended");
        return id;
    }

    private async Task AskedAsync(Scene scene, int more)
    {
        int before = _meety.Questions.Count;
        await scene.Server.UntilAsync(() => _meety.Questions.Count >= before + more);
    }

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
    {
        _meety.Configure(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
        builder.Services.AddSingleton(new WatchTimes { Between = TimeSpan.FromMilliseconds(100) });
        builder.Logging.AddProvider(new LogCollector(_logs));
    });
}
