using System.Collections.Concurrent;
using System.Net;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>A party can be in its call from several devices: Join here on another Nexus device, and a personal link for a
/// browser without Nexus. Meety's page returns to where it was opened from.</summary>
public sealed class JoinFromDevicesTests(PostgresServer postgres) : IAsyncLifetime
{
    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task JoinHere_WhileThePartyIsThere_EntersWithEverythingOff_AndSaysSo()
    {
        await using Scene scene = await SceneAsync();
        Device laptop = await scene.SecondDeviceAsync("bob", scene.Bob);
        Guid call = await ReadyAsync(scene);

        Accounts.Answer first = await laptop.ActAsync(call, "join");
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.False(first.Body.GetProperty("alsoElsewhere").GetBoolean()); // Bob is not there yet.
        Assert.Equal(900, first.Body.GetProperty("expiresInSeconds").GetInt32()); // Kept longer, the client asks again.

        _meety.Present(call, "caller", "recipient");
        await scene.Server.UntilAsync(async () => (await laptop.ActAsync(call, "join")).Body.GetProperty("alsoElsewhere").GetBoolean());
        Assert.Contains(_meety.CredentialRequests, admission => admission.Contains(
            "\"participant\":\"recipient\",\"displayName\":\"Bob Berg\",\"camera\":false,\"microphone\":false,\"sound\":false,\"joinDirectly\":true", StringComparison.Ordinal));

        // The device of the call coming back while Bob is still in the meeting elsewhere: everything off as well.
        Accounts.Answer own = await scene.Bob.ActAsync(call, "join");
        Assert.True(own.Body.GetProperty("alsoElsewhere").GetBoolean());
        Assert.Contains("\"microphone\":false,\"sound\":false", _meety.CredentialRequests.Last(), StringComparison.Ordinal);

        // Once Bob has left the meeting, the next entry is the first again, with the call type's devices.
        _meety.Present(call, "caller");
        await scene.Server.UntilAsync(async () => !(await scene.Bob.ActAsync(call, "join")).Body.GetProperty("alsoElsewhere").GetBoolean());
        Assert.Contains("\"microphone\":true,\"sound\":true", _meety.CredentialRequests.Last(), StringComparison.Ordinal);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
    }

    [Fact]
    public async Task JoinElsewhere_GivesAPersonalLinkForFiveMinutes_ThatStaysOnLeaving()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);

        Accounts.Answer given = await scene.Alice.ActAsync(call, "join-elsewhere");
        Assert.Equal(HttpStatusCode.OK, given.Status);
        Assert.StartsWith($"{FakeMeety.PublicUrl}/join#{FakeMeety.Admission}-", given.Body.GetProperty("url").GetString(), StringComparison.Ordinal);
        Assert.Equal(300, given.Body.GetProperty("expiresInSeconds").GetInt32());
        Assert.True(given.Headers.CacheControl?.NoStore);
        Assert.EndsWith(
            """{"deliver":"link","participant":"caller","displayName":"Alice Ahl","camera":false,"microphone":false,"sound":false,"joinDirectly":false,"expiresInSeconds":300,"onLeave":"stay"}]""",
            _meety.CredentialRequests.Last(), StringComparison.Ordinal);

        Accounts.Answer stranger = await scene.Carol.ActAsync(call, "join-elsewhere");
        Assert.Equal((HttpStatusCode.NotFound, Problems.CallNotFound), (stranger.Status, stranger.Type));
        await scene.Alice.ActAsync(call, "hang-up");
        Accounts.Answer over = await scene.Alice.ActAsync(call, "join-elsewhere");
        Assert.Equal(HttpStatusCode.Conflict, over.Status);
    }

    [Theory]
    [InlineData(null, "\"onLeave\":\"close\"}")]
    [InlineData("close", "\"onLeave\":\"close\"}")]
    [InlineData("return", "\"onLeave\":\"return\",\"returnUrl\":\"https://nexus.test/\"}")]
    [InlineData("closeOrReturn", "\"onLeave\":\"closeOrReturn\",\"returnUrl\":\"https://nexus.test/\"}")]
    public async Task Join_ReturnsAsTheClientAsks_ToTheWebClientOnly(string? onLeave, string expected)
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        Accounts.Answer joined = onLeave is null
            ? await scene.Alice.ActAsync(call, "join")
            : await scene.Alice.PostAsync($"/api/v1/calls/{call}/join", new { onLeave });
        Assert.Equal(HttpStatusCode.OK, joined.Status);
        Assert.Contains(expected, _meety.CredentialRequests.Last(), StringComparison.Ordinal);

        Accounts.Answer elsewhere = await scene.Alice.PostAsync($"/api/v1/calls/{call}/join", new { onLeave = "https://elsewhere.test" });
        Assert.Equal(HttpStatusCode.BadRequest, elsewhere.Status);
    }

    /// <summary>Meety's operator has not named the web client among the return origins: the page closes instead.</summary>
    [Fact]
    public async Task ReturnRefusedByMeety_ClosesInstead_AndSaysWhatToSet()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        _meety.RefuseReturns = true;
        Accounts.Answer joined = await scene.Alice.PostAsync($"/api/v1/calls/{call}/join", new { onLeave = "closeOrReturn" });
        Assert.Equal(HttpStatusCode.OK, joined.Status);
        Assert.EndsWith("\"onLeave\":\"close\"}]", _meety.CredentialRequests.Last(), StringComparison.Ordinal);
        Assert.Contains(_logs, line => line.Contains("Meety:Integrations:N:ReturnOrigins", StringComparison.Ordinal));
    }

    private static async Task<Guid> ReadyAsync(Scene scene)
    {
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, "accept")).Status);
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) is "ready");
        return call;
    }

    private async Task<Scene> SceneAsync() =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            _meety.Configure(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
            builder.Services.AddSingleton(new WatchTimes { Between = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(100) });
            builder.Logging.AddProvider(new LogCollector(_logs));
        });
}
