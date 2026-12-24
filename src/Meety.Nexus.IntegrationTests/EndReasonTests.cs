using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>A call that had a meeting says why it is over, in every answer about it.</summary>
public sealed class EndReasonTests(PostgresServer postgres) : IAsyncLifetime
{
    private FakeMeety _meety = null!;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Theory]
    [InlineData("the caller hangs up", "hungUp")]
    [InlineData("the recipient hangs up", "hungUp")]
    [InlineData("the caller calls again and ends it", "hungUp")]
    [InlineData("the meeting is over", "meetingOver")]
    [InlineData("the time is over", "timeLimit")]
    [InlineData("the recipient is disabled", "other")]
    [InlineData("another meeting runs under its name", "meetingOver")]
    public async Task EndedCall_SaysWhy_ToBoth(string what, string reason)
    {
        await using Scene scene = await SceneAsync(await postgres.CreateDatabaseAsync());
        Guid call = await ReadyAsync(scene);
        Assert.Null(await ReasonAsync(scene.Alice, call));

        switch (what)
        {
            case "the caller hangs up":
                Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "hang-up")).Status);
                break;
            case "the recipient hangs up":
                Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, "hang-up")).Status);
                break;
            case "the caller calls again and ends it":
                Assert.Equal(HttpStatusCode.OK, (await scene.Alice.CallAsync(scene.Carol, endCall: call)).Status);
                break;
            case "the meeting is over":
                _meety.AnswerQuestion = FakeMeety.Running(false);
                break;
            case "the time is over":
                scene.Clock.Forward(TimeSpan.FromHours(4));
                break;
            case "the recipient is disabled":
                Assert.Equal(0, (await scene.Server.CommandAsync("user", "disable", "bob")).ExitCode);
                break;
            case "another meeting runs under its name":
                _meety.Meetings[$"call:{call:N}"] = "o_later";
                break;
        }

        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) is "ended");
        Assert.Equal(reason, await ReasonAsync(scene.Alice, call));
        Assert.Equal(reason, (await PastCallAsync(scene.Alice, call)).GetProperty("endReason").GetString());
        if (what is not "the recipient is disabled")
        {
            Assert.Equal(reason, await ReasonAsync(scene.Bob, call));
        }
    }

    [Fact]
    public async Task CallWithoutAMeeting_HasNoReason()
    {
        await using Scene scene = await SceneAsync(await postgres.CreateDatabaseAsync());
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Null(await ReasonAsync(scene.Alice, call));
        await scene.Bob.ActAsync(call, "decline");
        Assert.Null(await ReasonAsync(scene.Alice, call));
    }

    /// <summary>The tables of 0.1.0, with a call that is over and one that is going on.</summary>
    [Fact]
    public async Task AfterAnUpdate_OldCallsHaveNoReason_AndPresentOnesGetOne()
    {
        string connection = await postgres.CreateDatabaseAsync();
        Guid over, present;
        Device alice;
        await using (Scene before = await SceneAsync(connection))
        {
            over = await ReadyAsync(before);
            await before.Alice.ActAsync(over, "hang-up");
            present = await ReadyAsync(before);
            alice = before.Alice;
        }

        await PostgresServer.ExecuteAsync(connection, "ALTER TABLE calls DROP CONSTRAINT ck_calls_end_reason, DROP COLUMN end_reason");
        Assert.Equal(1, await PostgresServer.ExecuteAsync(connection, "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_EndReason'"));

        await using RunningServer updated = await RunningServer.StartReadyAsync(connection, configure: Configure);
        alice = alice with { Server = updated };
        Assert.Equal(("ended", null), (await alice.StateAsync(over), await ReasonAsync(alice, over)));
        Assert.Equal("ready", await alice.StateAsync(present));
        await alice.ActAsync(present, "hang-up");
        Assert.Equal("hungUp", await ReasonAsync(alice, present));
    }

    private static async Task<string?> ReasonAsync(Device device, Guid call) =>
        (await device.GetAsync($"/api/v1/calls/{call}")).Body.GetProperty("call").GetProperty("endReason").GetString();

    private static async Task<JsonElement> PastCallAsync(Device device, Guid call) =>
        (await device.GetAsync("/api/v1/calls")).Body.GetProperty("calls").EnumerateArray().Single(past => past.GetProperty("id").GetGuid() == call);

    private static async Task<Guid> ReadyAsync(Scene scene)
    {
        Guid id = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "accept")).Status);
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(id) is "ready");
        return id;
    }

    private Task<Scene> SceneAsync(string connection) => Scene.CreateAsync(connection, Configure);

    private void Configure(Microsoft.AspNetCore.Builder.WebApplicationBuilder builder)
    {
        _meety.Configure(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
        builder.Services.AddSingleton(new WatchTimes { Between = TimeSpan.FromMilliseconds(100) });
    }
}
