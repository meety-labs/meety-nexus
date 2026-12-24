using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Nexus is killed, so it can neither save anything nor say goodbye, and starts again.</summary>
public sealed class NexusRestartTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("connecting")]
    [InlineData("ringing")]
    public async Task Call_GoesOnWithItsDeadline_AndIsAnswered(string state)
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        string connection = await postgres.CreateDatabaseAsync();
        await using ServerProcess server = new(connection, meety);
        await server.StartReadyAsync();
        (Device alice, Device bob, Guid id) = await CallingAsync(server, state);
        string before = await bob.TimelessSituationAsync();
        DateTime deadline = await DeadlineAsync(connection);
        await using Listener stream = await bob.ListenAsync();

        await server.KillAsync();
        Assert.Null(await stream.NextAsync());
        await server.StartReadyAsync();

        // Clients look again after connecting and find the same.
        await using Listener again = await bob.ListenAsync();
        Assert.Equal(before, await bob.TimelessSituationAsync());
        Assert.Equal(deadline, await DeadlineAsync(connection));
        Assert.Equal(HttpStatusCode.OK, (await bob.ActAsync(id, "ringing")).Status);
        Assert.Equal(HttpStatusCode.OK, (await bob.ActAsync(id, "accept")).Status);
        await UntilAsync(alice, id, "ready");
        Assert.Equal(HttpStatusCode.OK, (await alice.ActAsync(id, "join")).Status);
        Assert.Equal(HttpStatusCode.OK, (await bob.ActAsync(id, "join")).Status);
    }

    /// <summary>With the shortest times that can be set.</summary>
    [Theory]
    [InlineData("connecting", "unavailable")]
    [InlineData("ringing", "missed")]
    public async Task DeadlinePassesWhileNexusIsDown_NobodyReadsTheOldState(string state, string end)
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using ServerProcess server = new(connection, null, ("Nexus__Calls__ConnectingSeconds", "5"), ("Nexus__Calls__RingingSeconds", "5"));
        await server.StartReadyAsync();
        (Device alice, Device bob, Guid id) = await CallingAsync(server, state);
        await server.KillAsync();
        Assert.Equal(state, await PostgresServer.ReadAsync<string>(connection, "SELECT state FROM calls"));

        // Well past it, because clocks of virtual machines are set back by seconds now and then.
        while (await PostgresServer.ReadAsync<bool>(connection, "SELECT deadline > now() - interval '3 seconds' FROM calls"))
        {
            await Task.Delay(100, Cancelled);
        }

        // The first answers of all, long before the server looks for such calls by itself.
        server.Start();
        Accounts.Answer[] first = await Task.WhenAll(
            Persistence.UntilKnownAsync(() => alice.GetAsync($"/api/v1/calls/{id}")), Persistence.UntilKnownAsync(() => bob.GetAsync("/api/v1/calls/current")));
        Assert.Equal(end, first[0].Body.GetProperty("call").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, first[1].Body.GetProperty("current").ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await bob.CallAsync(alice)).Status);
    }

    [Fact]
    public async Task MeetingIsBeingCreated_TheNextStartAsksAgain_AndTheCallGetsItsMeeting()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using FakeMeety meety = await FakeMeety.StartAsync();
        meety.Answer = _ => release.Task;
        await using ServerProcess server = new(await postgres.CreateDatabaseAsync(), meety);
        await server.StartReadyAsync();
        (Device alice, Device bob, Guid id) = await CallingAsync(server, "ringing");
        Assert.Equal(HttpStatusCode.OK, (await bob.ActAsync(id, "accept")).Status);
        while (meety.Requests.IsEmpty)
        {
            await Task.Delay(20, Cancelled);
        }

        await server.KillAsync();
        meety.Answer = null;
        await server.StartReadyAsync();
        await UntilAsync(alice, id, "ready");
        Assert.Equal(2, meety.Requests.Count); // Meety finds the meeting under the call's name.
        Assert.Single(meety.Requests.Distinct());
        release.SetResult();
    }

    /// <summary>Whatever moment the end hits: what was confirmed is saved, and what was not can be repeated.</summary>
    [Fact]
    public async Task KilledUnderLoad_NothingIsLostOrDoneTwice()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using ServerProcess server = new(connection, null, ("Nexus__Calls__StartsPerMinute", "10000"), ("Nexus__Calls__ConnectingSeconds", "300"), ("Nexus__Accounts__EnrolmentsPerMinute", "1000"));
        await server.StartReadyAsync();
        List<(Device, Device)> pairs = [];
        for (int pair = 0; pair < 6; pair++)
        {
            pairs.Add((await Scene.SignInAsync(server, $"caller{pair}", "Caller"), await Scene.SignInAsync(server, $"recipient{pair}", "Recipient")));
        }

        using CancellationTokenSource enough = new();
        ConcurrentQueue<Guid> confirmed = [];
        Task working = Task.WhenAll(pairs.Select(pair => Persistence.CallAgainAndAgainAsync(pair.Item1, pair.Item2, confirmed, enough.Token)));
        for (int round = 0; round < 3; round++)
        {
            await Persistence.UntilMoreAsync(confirmed, working);
            await server.KillAsync();
            await server.StartReadyAsync();
        }

        await Persistence.UntilMoreAsync(confirmed, working);
        await enough.CancelAsync();
        await working;
        await Persistence.AssertNothingLostAsync(connection, confirmed);
    }

    private static async Task<(Device Alice, Device Bob, Guid Call)> CallingAsync(ServerProcess server, string state)
    {
        Device alice = await Scene.SignInAsync(server, "alice", "Alice Ahl");
        Device bob = await Scene.SignInAsync(server, "bob", "Bob Berg");
        Accounts.Answer answer = await alice.CallAsync(bob);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Guid id = answer.Body.GetProperty("call").GetProperty("id").GetGuid();
        if (state is "ringing")
        {
            Assert.Equal(HttpStatusCode.OK, (await bob.ActAsync(id, "ringing")).Status);
        }

        Assert.Equal(state, await alice.StateAsync());
        return (alice, bob, id);
    }

    private static Task<DateTime> DeadlineAsync(string connection) => PostgresServer.ReadAsync<DateTime>(connection, "SELECT deadline FROM calls");

    private static async Task UntilAsync(Device device, Guid call, string state)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await device.StateAsync(call) != state)
        {
            await Task.Delay(20, limit.Token);
        }
    }
}
