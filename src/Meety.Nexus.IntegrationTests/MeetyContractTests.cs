using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What Nexus expects of Meety, asked of the released Meety itself. All other tests use
/// <see cref="FakeMeety"/>.</summary>
public sealed class MeetyContractTests(PostgresServer postgres, MeetyServer meety) : IClassFixture<MeetyServer>
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Calls_GetAMeeting_AndEachDeviceItsOwnAdmission()
    {
        ConcurrentQueue<string> logs = [];
        Assert.Equal(("failed", "unavailable", null), await CallAsync("a-wrong-key-0123456789-0123456789-0123456789", logs));
        Assert.Contains(logs, line => line.Contains("(status 401): the key in Nexus:Meety:ApiKey is wrong", StringComparison.Ordinal));

        (string state, string? failure, string? link) = await CallAsync();
        Assert.Equal(("ready", null), (state, failure));
        Assert.Matches($"^{MeetyServer.PublicUrl}/join#[A-Za-z0-9_-]+$", link);
    }

    [Fact]
    public async Task Client_CreatesFindsAdmitsAndEnds_ByReference()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder => meety.Configure(builder));
        MeetyClient client = server.Services.GetRequiredService<MeetyClient>();
        string reference = MeetyClient.ReferenceOf(Guid.NewGuid());
        CallMeetingRequest request = new(reference, DateTimeOffset.UtcNow.AddSeconds(30), TimeSpan.FromMinutes(130));

        CallMeetingAnswer created = await client.CreateForCallAsync(request, Cancelled);
        Assert.Null(created.Failure);
        Assert.StartsWith("o_", created.Occurrence, StringComparison.Ordinal);
        Assert.Equal(created, await client.CreateForCallAsync(request, Cancelled)); // found again
        Assert.Equal(new CallMeetingAnswer(null, CallFailure.Unavailable), await client.CreateForCallAsync(request with { CreateBefore = DateTimeOffset.UtcNow.AddSeconds(-1), Reference = MeetyClient.ReferenceOf(Guid.NewGuid()) }, Cancelled));

        MeetingStatus status = await client.StatusAsync(reference, Cancelled);
        Assert.Equal((MeetingPresence.Running, created.Occurrence, true), (status.Presence, status.Occurrence, status.PoliciesKnown));
        Assert.Contains(await client.ListAsync(Cancelled) ?? [], listed => listed.Id == reference && listed.Occurrence == created.Occurrence);

        AdmissionAnswer link = await client.AdmitAsync(reference, new AdmissionRequest("caller", "Älva 👩‍👩‍👧 Öst", Camera: true, Microphone: true, JoinDirectly: true,
            ExpiresIn: TimeSpan.FromMinutes(15), OnLeave: LeaveAction.Close), Cancelled);
        Assert.Matches($"^{MeetyServer.PublicUrl}/join#", link.Link);
        AdmissionAnswer credentials = await client.AdmitAsync(reference, new AdmissionRequest("recipient", "Bob", Credentials: true), Cancelled);
        Assert.Equal((MeetyServer.MediaUrl, 300), (credentials.Credentials?.ServerUrl, credentials.Credentials?.ExpiresInSeconds));
        Assert.NotEqual(link.Connection, credentials.Connection);
        Assert.True(await client.RemoveConnectionAsync(reference, credentials.Connection!, Cancelled));

        Assert.True(await client.EndAsync(reference, created.Occurrence, Cancelled));
        Assert.Equal(MeetingPresence.Absent, (await client.StatusAsync(reference, Cancelled)).Presence);
        Assert.Equal(AdmissionFailure.Absent, (await client.AdmitAsync(reference, new AdmissionRequest("caller", "Alice"), Cancelled)).Failure);
        Assert.True(await client.EndAsync(reference, created.Occurrence, Cancelled)); // also when it no longer runs
    }

    [Fact]
    public async Task OpenMeeting_HasACommonLink()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder => meety.Configure(builder));
        MeetingAnswer open = await server.Services.GetRequiredService<MeetyClient>().CreateOpenAsync(DateTimeOffset.UtcNow.AddSeconds(30), Cancelled);
        Assert.Null(open.Failure);
        Assert.Matches($"^{MeetyServer.PublicUrl}/join#[A-Za-z0-9_-]+$", open.Link);
    }

    /// <summary>Meety creates nothing for a planned meeting: the link works only in its time.</summary>
    [Fact]
    public async Task PlannedMeeting_GetsALink_OrTheReasonWhyNot()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder => meety.Configure(builder));
        MeetyClient client = server.Services.GetRequiredService<MeetyClient>();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(2).ToOffset(TimeSpan.FromHours(1));
        PlanningAnswer planned = await client.ScheduleAsync(start, start.AddHours(1), Cancelled);
        Assert.Null(planned.Failure);
        Assert.Matches($"^{MeetyServer.PublicUrl}/conference/[A-Za-z0-9_.-]+$", planned.Link);

        Assert.Equal(PlanningFailure.InvalidTimes, (await client.ScheduleAsync(start, start.AddHours(13), Cancelled)).Failure);
        Assert.Equal(PlanningFailure.InvalidTimes, (await client.ScheduleAsync(start, start.AddHours(-1), Cancelled)).Failure);
    }

    [Fact]
    public async Task Description_NamesEverythingThatNexusUses()
    {
        JsonElement description = await DescriptionAsync();
        Assert.NotEmpty(description.GetProperty("info").GetProperty("version").GetString()!);
        JsonElement paths = description.GetProperty("paths");
        string schemas = description.GetProperty("components").GetProperty("schemas").ToString();
        Assert.All(
            (string[])["reference", "access", "createBefore", "startTimeoutSeconds", "departureTimeoutSeconds", "maxConnections", "maxDurationMinutes", "occurrence",
                "link", "state", "policies", "connections", "participant", "connection", "deliver", "displayName", "camera", "microphone", "sound", "joinDirectly",
                "expiresInSeconds", "onLeave", "returnUrl", "credentials", "serverUrl", "accessToken"],
            field => Assert.Contains($"\"{field}\"", schemas, StringComparison.Ordinal));

        JsonElement create = paths.GetProperty("/integration/v1/meetings").GetProperty("post").GetProperty("responses");
        Assert.All((string[])["urn:meety:reference-conflict", "urn:meety:too-late", "urn:meety:invalid-meeting", "urn:meety:server-busy", "urn:meety:media-unavailable"],
            type => Assert.Contains(type, create.ToString(), StringComparison.Ordinal));
        Assert.True(create.GetProperty("503").GetProperty("headers").TryGetProperty("Retry-After", out _));
        Assert.True(paths.GetProperty("/integration/v1/meetings").TryGetProperty("get", out _));

        JsonElement meeting = paths.GetProperty("/integration/v1/meetings/{id}");
        Assert.True(meeting.GetProperty("get").GetProperty("responses").TryGetProperty("503", out _));
        Assert.True(meeting.GetProperty("delete").GetProperty("responses").TryGetProperty("204", out _));
        Assert.True(paths.GetProperty("/integration/v1/meetings/{id}/connections/{connection}").GetProperty("delete").GetProperty("responses").TryGetProperty("204", out _));
        Assert.All((string[])["urn:meety:conference-not-found", "urn:meety:conference-full", "urn:meety:participant-limit", "urn:meety:policies-unknown", "urn:meety:server-busy"],
            type => Assert.Contains(type, paths.GetProperty("/integration/v1/meetings/{id}/admissions").GetProperty("post").GetProperty("responses").ToString(), StringComparison.Ordinal));

        JsonElement plan = paths.GetProperty("/integration/v1/scheduled-meetings").GetProperty("post");
        Assert.All((string[])["startsAt", "endsAt"], field => Assert.Contains($"\"{field}\"", schemas, StringComparison.Ordinal));
        Assert.Contains("urn:meety:invalid-schedule", plan.GetProperty("responses").ToString(), StringComparison.Ordinal);
        Assert.True(plan.GetProperty("responses").TryGetProperty("404", out _));
    }

    /// <summary>The dashboard asks without the key, so it cannot use up the attempts that Meety allows.</summary>
    [Fact]
    public async Task Check_FindsVersionAndIntegrationApi()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder => meety.Configure(builder));
        MeetyState state = await server.Services.GetRequiredService<MeetyClient>().CheckAsync(Cancelled);
        Assert.Equal((true, true), (state.Reachable, state.IntegrationApi));
        Assert.Matches("^[0-9]+\\.[0-9]+\\.[0-9]+", state.Version);
    }

    private async Task<JsonElement> DescriptionAsync()
    {
        using HttpClient client = new() { BaseAddress = meety.Address };
        using HttpResponseMessage response = await client.GetAsync(new Uri("/integration/openapi/v1.json", UriKind.Relative), Cancelled);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // also without a key
        return await response.Content.ReadFromJsonAsync<JsonElement>(Cancelled);
    }

    private async Task<(string State, string? Failure, string? Link)> CallAsync(string? key = null, ConcurrentQueue<string>? logs = null)
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            if (key is null)
            {
                meety.Configure(builder);
            }
            else
            {
                meety.Configure(builder, key);
            }

            builder.Logging.AddProvider(new LogCollector(logs ?? []));
        });
        Guid id = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(id, "accept");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(30));
        while (true)
        {
            JsonElement call = (await scene.Alice.GetAsync($"/api/v1/calls/{id}")).Body.GetProperty("call");
            string state = call.GetProperty("state").GetString()!;
            if (state is not "provisioning")
            {
                Accounts.Answer joined = await scene.Bob.ActAsync(id, "join");
                return (state, call.TryGetProperty("failure", out JsonElement failure) ? failure.GetString() : null,
                    joined.Status is HttpStatusCode.OK ? joined.Body.GetProperty("url").GetString() : null);
            }

            await Task.Delay(50, limit.Token);
        }
    }
}
