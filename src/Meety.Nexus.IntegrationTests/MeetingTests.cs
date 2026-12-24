using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>From the accepted call to the link of the meeting.</summary>
public sealed class MeetingTests(PostgresServer postgres) : IAsyncLifetime
{
    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task AcceptedCall_GetsOneMeeting_AndOnlyTheTwoUsersGetIn()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        await using Listener alice = await scene.Alice.ListenAsync();
        Guid id = await AcceptedAsync(scene);
        await alice.UntilRevisionAsync(3); // connecting, provisioning, ready
        await UntilAsync(scene, id, "ready");

        HashSet<string> links = [];
        // Every device of the two, also one that did not take the call.
        foreach (Device device in (Device[])[scene.Alice, scene.Bob, scene.Alice, phone])
        {
            Accounts.Answer joined = await device.ActAsync(id, "join");
            Assert.Equal(HttpStatusCode.OK, joined.Status);
            string link = joined.Body.GetProperty("url").GetString()!;
            Assert.StartsWith($"{FakeMeety.PublicUrl}/join#{FakeMeety.Admission}-", link, StringComparison.Ordinal);
            Assert.True(links.Add(link)); // A connection of its own each time.
            Assert.True(joined.Headers.CacheControl?.NoStore);
        }

        Accounts.Answer stranger = await scene.Carol.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.NotFound, Problems.CallNotFound), (stranger.Status, stranger.Type));

        // One restricted meeting under the call's name, with the key: only admissions lead in.
        string reference = $"call:{id:N}";
        string created = Assert.Single(_meety.Requests);
        Assert.StartsWith(
            $$"""POST /integration/v1/meetings Bearer {{FakeMeety.Key}} [{"reference":"{{reference}}","access":"restricted","createBefore":""", created, StringComparison.Ordinal);
        Assert.EndsWith("""
            "startTimeoutSeconds":120,"departureTimeoutSeconds":15,"maxConnections":8,"maxDurationMinutes":250}]
            """, created, StringComparison.Ordinal);

        // Nobody's camera goes on in an audio call.
        Assert.Equal(4, _meety.CredentialRequests.Count);
        Assert.All(_meety.CredentialRequests, admission =>
        {
            Assert.StartsWith($"POST /integration/v1/meetings/{reference}/admissions Bearer {FakeMeety.Key} [", admission, StringComparison.Ordinal);
            Assert.Contains("\"camera\":false,\"microphone\":true,\"sound\":true,\"joinDirectly\":true,\"expiresInSeconds\":900,\"onLeave\":\"close\"}", admission, StringComparison.Ordinal);
        });
        Assert.Equal(2, _meety.CredentialRequests.Count(admission => admission.Contains("\"participant\":\"caller\"", StringComparison.Ordinal)));

        Assert.Equal(_meety.Meetings[reference], await StoredOccurrenceAsync(scene, id));
        await phone.ActAsync(id, "hang-up");
        Assert.Empty(await StoredOccurrenceAsync(scene, id));
        Accounts.Answer late = await scene.Alice.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.Conflict, Problems.CallMovedOn), (late.Status, late.Type));
        AssertNothingSecretInLogs(FakeMeety.Admission);
    }

    [Fact]
    public async Task FirstStart_LogsNeitherWarningsNorErrors()
    {
        await using Scene scene = await SceneAsync();
        // The .NET image in CI sets a port that the test replaces. That warning is not about Nexus.
        Assert.DoesNotContain(_logs, line => (line.StartsWith("Warning", StringComparison.Ordinal) && !line.Contains("HTTP_PORTS", StringComparison.Ordinal))
            || line.StartsWith("Error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeviceThatIsSignedOutWhileItWaits_GetsNoLink()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        ConcurrentQueue<Task<Accounts.Answer>> waiting = [];
        await scene.Server.Changes.RunAsync([scene.Bob.User], async change =>
        {
            waiting.Enqueue(scene.Bob.ActAsync(id, "join"));
            await scene.UntilSomebodyWaitsAsync();
            change.Database.Devices.RemoveRange(change.Database.Devices.Where(device => device.UserId == scene.Bob.User));
            return true;
        }, Cancelled);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.Single(waiting)).Status);
    }

    [Fact]
    public async Task VideoCall_OpensWithCamera()
    {
        await using Scene scene = await SceneAsync();
        Guid id = (await scene.Alice.CallAsync(scene.Bob, type: "video")).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(id, "accept");
        await UntilAsync(scene, id, "ready");
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(id, "join")).Status);
        Assert.Contains("\"camera\":true,\"microphone\":true,", Assert.Single(_meety.CredentialRequests), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AcceptingClientDisconnectsAtOnce_TheMeetingIsCreatedAllTheSame()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await CallAsync(scene);
        await using Listener alice = await scene.Alice.ListenAsync();
        using CancellationTokenSource request = new();
        ConcurrentQueue<Task> requests = [];
        await scene.Server.Changes.RunAsync([scene.Bob.User], async _ =>
        {
            requests.Enqueue(AcceptAsync());
            await scene.UntilSomebodyWaitsAsync();
            await request.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Assert.Single(requests));
            return true;
        }, Cancelled);

        await alice.UntilRevisionAsync(3);
        await UntilAsync(scene, id, "ready");
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(id, "join")).Status);

        async Task AcceptAsync()
        {
            using HttpRequestMessage accept = new(HttpMethod.Post, new Uri($"/api/v1/calls/{id}/accept", UriKind.Relative));
            accept.Headers.Authorization = new AuthenticationHeaderValue("Bearer", scene.Bob.Token);
            using HttpResponseMessage response = await scene.Server.Client.SendAsync(accept, request.Token);
        }
    }

    [Fact]
    public async Task CallsThatNobodyAccepts_AskForNoMeeting()
    {
        await using Scene scene = await SceneAsync();
        await scene.Bob.ActAsync(await CallAsync(scene), "decline");
        await scene.Alice.ActAsync(await CallAsync(scene), "cancel");
        Guid missed = await CallAsync(scene);
        await scene.Bob.ActAsync(missed, "ringing");
        Assert.Equal("busy", (await scene.Carol.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("state").GetString());
        scene.Clock.Forward(TimeSpan.FromSeconds(45));
        await UntilAsync(scene, missed, "missed");
        Guid unavailable = await CallAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        await UntilAsync(scene, unavailable, "unavailable");
        await Task.Delay(1200, Cancelled); // two rounds of the worker
        Assert.Empty(_meety.Requests);
    }

    [Theory]
    [InlineData("https://other.test/join#abc")]
    [InlineData("https://meet.test.evil.test/join#abc")]
    [InlineData("https://meet.test@evil.test/join#abc")]
    [InlineData("https://somebody@meet.test/join#abc")]
    [InlineData("https://meet.test:8443/join#abc")]
    [InlineData("http://meet.test/join#abc")]
    [InlineData("https://meet.test/join")]
    [InlineData("https://meet.test/join?x=1#abc")]
    [InlineData("https://meet.test/conference/abc")]
    [InlineData("/join#abc")]
    [InlineData(null)]
    public async Task AdmissionToSomewhereElse_IsNeverHandedOut(string? link)
    {
        _meety.AnswerCredentials = context => context.Response.WriteAsJsonAsync(
            new { participant = "p_test", connection = "c_test", expiresAt = DateTimeOffset.UnixEpoch, link });
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        Accounts.Answer refused = await scene.Alice.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.Unavailable), (refused.Status, refused.Type));
        Assert.Equal("ready", await scene.Alice.StateAsync(id));
        Assert.Contains(_logs, line => line.StartsWith("Error", StringComparison.Ordinal)
            && (link is null || line.Contains("Nexus:Meety:PublicUrl", StringComparison.Ordinal)));
        AssertNothingSecretInLogs("#abc");
    }

    /// <summary>A full meeting is told apart from an outage on every way in, and asked about less often; the call stays ready.</summary>
    [Theory]
    [InlineData("urn:meety:conference-full", "join")]
    [InlineData("urn:meety:participant-limit", "join-elsewhere")]
    [InlineData("urn:meety:conference-full", "media-credentials")]
    public async Task FullMeeting_IsMeetingFull_NotAnOutage(string type, string action)
    {
        _meety.AnswerCredentials = FakeMeety.Problem(StatusCodes.Status409Conflict, type);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        Accounts.Answer refused = await scene.Alice.ActAsync(id, action);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.MeetingFull), (refused.Status, refused.Type));
        Assert.Equal(TimeSpan.FromSeconds(10), refused.Headers.RetryAfter?.Delta);
        Assert.Equal("ready", await scene.Alice.StateAsync(id));
    }

    [Theory]
    [InlineData(401, "urn:meety:api-key-invalid", "Error")]
    [InlineData(404, null, "Error")]
    [InlineData(409, "urn:meety:reference-conflict", "Error")]
    [InlineData(410, "urn:meety:too-late", null)]
    [InlineData(429, "urn:meety:rate-limited", "Error")]
    [InlineData(400, "urn:meety:invalid-meeting", "Error")]
    [InlineData(302, null, "Error")]
    public async Task Refusal_FailsTheCall_IsNotRepeated_AndTellsTheOperator(int status, string? type, string? level)
    {
        _meety.Answer = FakeMeety.Problem(status, type, retryAfter: 1);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "failed");
        Assert.Equal("unavailable", (await CallAsync(scene.Bob, id)).GetProperty("failure").GetString());
        Assert.Null(await scene.Alice.StateAsync()); // Nobody is busy any more.
        await Task.Delay(1500, Cancelled);
        Assert.Single(_meety.Requests);
        Assert.True(level is null || _logs.Any(line => line.StartsWith($"{level} Meety", StringComparison.Ordinal)));
        AssertNothingSecretInLogs();
    }

    /// <summary>Meety finds the meeting under the call's name again, so asking again is safe; somebody waits, so not for long.</summary>
    [Theory]
    [InlineData(503, "urn:meety:server-busy", "noFreeMeeting")]
    [InlineData(503, "urn:meety:media-unavailable", "unavailable")]
    [InlineData(500, null, "unavailable")]
    [InlineData(0, null, "unavailable")]
    public async Task Failure_IsAskedAgainTwice_ThenTheCallFails(int status, string? type, string failure)
    {
        _meety.Answer = status == 0
            ? context =>
            {
                context.Abort();
                return Task.CompletedTask;
            }
        : FakeMeety.Problem(status, type, retryAfter: 1);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "failed");
        Assert.Equal(failure, (await CallAsync(scene.Bob, id)).GetProperty("failure").GetString());
        await Task.Delay(1500, Cancelled);
        Assert.Equal(3, _meety.Requests.Count);
        Assert.Contains(_logs, line => line.StartsWith("Warning Meety did not create the meeting", StringComparison.Ordinal));
        AssertNothingSecretInLogs();
    }

    [Fact]
    public async Task MeetyIsBusy_TheCallGetsTheMeeting_WhenItIsFreeSoon()
    {
        int requests = 0;
        _meety.Answer = context => Interlocked.Increment(ref requests) == 3
            ? _meety.CreateAsync(context)
            : FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 1)(context);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        Assert.Equal(3, _meety.Requests.Count);
        await scene.Alice.ActAsync(id, "hang-up");

        // A pause that ends after the deadline is of no use.
        _meety.Answer = FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 30);
        Guid late = await AcceptedAsync(scene);
        await UntilAsync(scene, late, "failed");
        Assert.Equal(4, _meety.Requests.Count);
    }

    /// <summary>A meeting with lower limits is better than none: Meety's own apply.</summary>
    [Theory]
    [InlineData("maxConnections")]
    [InlineData("maxDurationMinutes")]
    public async Task LimitBeyondTheOperators_IsLeftOut(string field)
    {
        _meety.Answer = context => (context.Items["body"] as string ?? "").Contains($"\"{field}\"", StringComparison.Ordinal)
            ? FakeMeety.Problem(400, "urn:meety:invalid-meeting", field: field)(context)
            : _meety.CreateAsync(context);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        Assert.Equal(2, _meety.Requests.Count);
        Assert.DoesNotContain(field, _meety.Requests.Last(), StringComparison.Ordinal);
        Assert.Contains(_logs, line => line.StartsWith("Warning Meety's operator allows less", StringComparison.Ordinal) && line.Contains(field, StringComparison.Ordinal));
    }

    /// <summary>With the shortest time that can be set. The request ends with the call, so Meety's silence
    /// keeps nobody else waiting.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MeetyDoesNotFinishItsAnswer_TheCallFailsAtItsDeadline_AndTheNextOneWorks(bool begins)
    {
        TaskCompletionSource givenUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            context.RequestAborted.Register(givenUp.SetResult);
            if (begins)
            {
                context.Response.StatusCode = StatusCodes.Status201Created;
                await context.Response.WriteAsync("{\"key\":\"abc\",", Cancelled);
                await context.Response.Body.FlushAsync(Cancelled);
            }

            await givenUp.Task;
        };
        await using Scene scene = await SceneAsync(provisioningSeconds: 5);
        Guid id = await AcceptedAsync(scene);
        long accepted = Stopwatch.GetTimestamp();
        await UntilAsync(scene, id, "failed");
        Assert.InRange(Stopwatch.GetElapsedTime(accepted).TotalSeconds, 3.5, 7);
        Assert.Equal("unavailable", (await CallAsync(scene.Alice, id)).GetProperty("failure").GetString());
        await givenUp.Task.WaitAsync(TimeSpan.FromSeconds(3), Cancelled);
        _meety.Answer = null;
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
        Assert.Equal(2, _meety.Requests.Count);
    }

    /// <summary>Slow is not too late.</summary>
    [Fact]
    public async Task MeetyNeedsAWhile_TheCallWaits()
    {
        _meety.Answer = async context =>
        {
            await Task.Delay(3000, Cancelled);
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync(provisioningSeconds: 5);
        Guid id = await AcceptedAsync(scene);
        await Task.Delay(2000, Cancelled);
        Assert.Equal("provisioning", await scene.Alice.StateAsync(id));
        await UntilAsync(scene, id, "ready");
    }

    /// <summary>The clock jumps over the deadline while the answer is on its way, so Nexus still waits for it.</summary>
    [Fact]
    public async Task MeetyAnswersAfterTheDeadline_TheMeetingIsDiscarded()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        scene.Clock.Forward(TimeSpan.FromSeconds(30));
        await UntilAsync(scene, id, "failed");
        release.SetResult();
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
        Assert.Equal("failed", await scene.Bob.StateAsync(id));
        Assert.Empty(await StoredOccurrenceAsync(scene, id));
        Assert.Equal(HttpStatusCode.Conflict, (await scene.Alice.ActAsync(id, "join")).Status);
    }

    [Fact]
    public async Task MeetyIsAway_CallsFailSoon_AndWorkAgainWhenItReturns()
    {
        FakeMeety gone = await FakeMeety.StartAsync();
        string address = gone.ApiUrl;
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            Configure(builder);
            gone.Configure(builder);
        });
        Guid before = await AcceptedAsync(scene);
        await UntilAsync(scene, before, "ready");
        await scene.Alice.ActAsync(before, "hang-up");
        await gone.DisposeAsync();

        Guid id = await AcceptedAsync(scene);
        long accepted = Stopwatch.GetTimestamp();
        await UntilAsync(scene, id, "failed");
        Assert.True(Stopwatch.GetElapsedTime(accepted) < TimeSpan.FromSeconds(10));
        Assert.Equal("unavailable", (await CallAsync(scene.Bob, id)).GetProperty("failure").GetString());
        Assert.Equal(HttpStatusCode.OK, await scene.Server.StatusAsync("/health/ready"));
        Assert.Contains(_logs, line => line.StartsWith("Warning Meety cannot be reached", StringComparison.Ordinal));

        await using FakeMeety back = await FakeMeety.StartAsync(address);
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
    }

    /// <summary>Nexus can say nothing about the meeting, which goes on. It only hands out no link any more.</summary>
    [Fact]
    public async Task HangingUp_EndsTheCallForBoth_AndMeetyIsNotAsked()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        await using Listener alice = await scene.Alice.ListenAsync();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "hang-up")).Status);
        Assert.StartsWith("call ", await alice.NextAsync(), StringComparison.Ordinal);
        foreach (Device device in (Device[])[scene.Alice, scene.Bob])
        {
            Assert.Null(await device.StateAsync());
            Assert.Equal("ended", await device.StateAsync(id));
            Accounts.Answer refused = await device.ActAsync(id, "join");
            Assert.Equal((HttpStatusCode.Conflict, Problems.CallMovedOn), (refused.Status, refused.Type));
        }

        Assert.Empty(await StoredOccurrenceAsync(scene, id));
        Assert.Single(_meety.Requests);
        await UntilAsync(scene, await AcceptedAsync(scene), "ready"); // Both can call again at once.
    }

    [Fact]
    public async Task CancelledWhileMeetyCreates_TheMeetingIsDiscarded()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        Assert.Equal("provisioning", await scene.Alice.StateAsync());
        string marked = $"SELECT meeting_requested_at IS NOT NULL FROM calls WHERE id = '{id}'";
        Assert.True(await PostgresServer.ReadAsync<bool>(scene.Connection, marked)); // saved before asking
        await scene.Alice.ActAsync(id, "cancel");
        long revision = await scene.Alice.RevisionAsync();
        release.SetResult();

        // The next call gets a meeting, so the late answer was handled before or at the same time.
        Guid next = await AcceptedAsync(scene);
        await UntilAsync(scene, next, "ready");
        Assert.Equal("cancelled", await scene.Bob.StateAsync(id));
        Assert.Empty(await StoredOccurrenceAsync(scene, id));
        Assert.False(await PostgresServer.ReadAsync<bool>(scene.Connection, marked));
        Assert.Equal(revision + 3, await scene.Alice.RevisionAsync());
    }

    /// <summary>Nobody knows whether Meety created the meeting, so the next start asks again and Meety finds it.</summary>
    [Fact]
    public async Task NexusStopsWhileMeetyCreates_TheNextStartAsksAgain_AndTheCallGetsItsMeeting()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = _ => release.Task;
        string connection = await postgres.CreateDatabaseAsync();
        Guid id;
        Device alice;
        await using (Scene scene = await SceneAsync(connection))
        {
            id = await AcceptedAsync(scene);
            alice = scene.Alice;
            await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        }

        _meety.Answer = null;
        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: _meety.Configure);
        Device again = alice with { Server = server };
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await again.StateAsync(id) != "ready")
        {
            await Task.Delay(20, limit.Token);
        }

        Assert.Equal(2, _meety.Requests.Count);
        Assert.Single(_meety.Requests.Distinct());
        release.SetResult();
    }

    [Fact]
    public async Task TwoDevicesAcceptAtTheSameMoment_OneMeetingIsCreated_ForOneOfThem()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        Guid id = await CallAsync(scene);
        Accounts.Answer[] both = await Task.WhenAll(scene.Bob.ActAsync(id, "accept"), phone.ActAsync(id, "accept"));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(answer => answer.Status).Order());
        await UntilAsync(scene, id, "ready");
        Accounts.Answer[] joined = [await scene.Bob.ActAsync(id, "join"), await phone.ActAsync(id, "join")];
        Assert.All(joined, answer => Assert.Equal(HttpStatusCode.OK, answer.Status)); // Both are Bob's.
        await Task.Delay(1200, Cancelled);
        Assert.Single(_meety.Requests);
    }

    /// <summary>Another server could own the database by now, so nothing may go on. Whoever owns it asks again.</summary>
    [Fact]
    public async Task OwnershipIsLostWhileMeetyCreates_TheRequestIsGivenUp_AndTheNewOwnerAsksAgain()
    {
        TaskCompletionSource givenUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        _meety.Answer = context =>
        {
            if (Interlocked.Increment(ref requests) > 1)
            {
                return _meety.CreateAsync(context);
            }

            context.RequestAborted.Register(givenUp.SetResult);
            return givenUp.Task;
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        await RestoreAsync(scene);
        await givenUp.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancelled);
        await UntilAsync(scene, id, "ready");
        Assert.Equal(2, _meety.Requests.Count);
    }

    [Fact]
    public async Task OwnershipIsLostWhileMeetyIsBusy_OnlyTheNewOwnerAsks()
    {
        bool restored = false;
        _meety.Answer = context => Volatile.Read(ref restored)
            ? _meety.CreateAsync(context)
            : FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 2)(context);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        Volatile.Write(ref restored, true);
        await RestoreAsync(scene);
        await UntilAsync(scene, id, "ready");
        await Task.Delay(2500, Cancelled);
        Assert.Equal(2, _meety.Requests.Count);
    }

    /// <summary>The framework creates keys on its own, but only the owner may write.</summary>
    [Fact]
    public async Task ServerThatIsNotTheOwner_WritesNoKey()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(
            connection, RunningServer.ShortTimes with { Check = TimeSpan.FromHours(1) }, RunningServer.WithoutBackgroundWork);
        await PostgresServer.ExecuteAsync(connection, "UPDATE instance SET owner = gen_random_uuid()"); // It has not noticed.
        IDataProtector protector = server.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
        Assert.ThrowsAny<Exception>(() => protector.Protect("x"u8.ToArray()));
        Assert.Equal(0, await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM data_protection_keys"));
    }

    /// <summary>Nothing of a call is encrypted: without the keys it goes on.</summary>
    [Fact]
    public async Task KeyIsGone_TheCallGoesOn()
    {
        string connection = await postgres.CreateDatabaseAsync();
        Guid id;
        Device alice;
        await using (Scene scene = await SceneAsync(connection))
        {
            id = await AcceptedAsync(scene);
            await UntilAsync(scene, id, "ready");
            alice = scene.Alice;
        }

        await PostgresServer.ExecuteAsync(connection, "DELETE FROM data_protection_keys");
        await using RunningServer without = await RunningServer.StartReadyAsync(connection, configure: Configure);
        Assert.Equal(HttpStatusCode.OK, (await (alice with { Server = without }).ActAsync(id, "join")).Status);
        Assert.Equal("ready", await (alice with { Server = without }).StateAsync());
    }

    [Fact]
    public async Task ManyCalls_AreFourRequestsAtATime()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        List<(Device Caller, Guid Call)> calls = [];
        for (int pair = 0; pair < 6; pair++)
        {
            Device caller = await scene.SignInAsync($"caller{pair}");
            Device recipient = await scene.SignInAsync($"recipient{pair}");
            Guid id = (await caller.CallAsync(recipient)).Body.GetProperty("call").GetProperty("id").GetGuid();
            await recipient.ActAsync(id, "accept");
            calls.Add((caller, id));
        }

        await scene.Server.UntilAsync(() => _meety.Requests.Count == 4);
        await Task.Delay(1200, Cancelled);
        Assert.Equal(4, _meety.Requests.Count);
        release.SetResult();
        foreach ((Device caller, Guid id) in calls)
        {
            await UntilAsync(scene, id, "ready", caller);
        }

        Assert.Equal((6, 4), (_meety.Requests.Count, _meety.MostAtOnce));
    }

    /// <summary>As if the operator restored a backup while the server runs. It then takes over anew.</summary>
    private static async Task RestoreAsync(Scene scene)
    {
        Ownership before = scene.Server.Owner.Current!;
        await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE instance SET owner = gen_random_uuid()");
        await scene.Server.UntilAsync(() => scene.Server.Owner.Current is { } now && now != before);
    }

    private static async Task<Guid> CallAsync(Scene scene) =>
        (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();

    private static async Task<JsonElement> CallAsync(Device device, Guid id) => (await device.GetAsync($"/api/v1/calls/{id}")).Body.GetProperty("call");

    private static async Task<Guid> AcceptedAsync(Scene scene)
    {
        Guid id = await CallAsync(scene);
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "accept")).Status);
        return id;
    }

    private static async Task UntilAsync(Scene scene, Guid id, string state, Device? device = null)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        string? now;
        while ((now = await (device ?? scene.Alice).StateAsync(id)) != state)
        {
            Assert.False(limit.IsCancellationRequested, $"Still {now} instead of {state}.");
            await Task.Delay(20, Cancelled);
        }
    }

    private static Task<string> StoredOccurrenceAsync(Scene scene, Guid id) =>
        PostgresServer.ReadAsync<string>(scene.Connection, $"SELECT coalesce(meeting_occurrence, '') FROM calls WHERE id = '{id}'");

    private void AssertNothingSecretInLogs(string? link = null)
    {
        Assert.NotEmpty(_logs);
        Assert.DoesNotContain(_logs, line => line.Contains(FakeMeety.Key, StringComparison.Ordinal) || (link is not null && line.Contains(link, StringComparison.Ordinal)));
    }

    private async Task<Scene> SceneAsync(string? connection = null, int provisioningSeconds = 30) =>
        await Scene.CreateAsync(connection ?? await postgres.CreateDatabaseAsync(), builder =>
        {
            Configure(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Calls:ProvisioningSeconds", $"{provisioningSeconds}")]);
        });

    private void Configure(WebApplicationBuilder builder)
    {
        _meety.Configure(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
        builder.Logging.AddProvider(new LogCollector(_logs));
    }
}
