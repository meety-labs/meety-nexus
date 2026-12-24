using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Meety.Nexus.Server.Meetings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Notifications are hints that make Nexus act sooner; the cleanup through Meety's listing ends what no call
/// needs. Readings every two minutes would be too slow to notice here, so what happens comes from them.</summary>
public sealed class MeetingSyncTests(PostgresServer postgres) : IAsyncLifetime
{
    private const string Secret = "notification-secret-that-no-log-contains-0123";
    private const string KeyId = "k1";

    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task MeetingEnded_OfTheCallsOccurrence_EndsTheCallAtOnce()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        Assert.Equal(HttpStatusCode.NoContent, await NotifyAsync(scene, Ended(call, "o_other", "n_1")));
        Assert.Equal("ready", await scene.Alice.StateAsync(call)); // another occurrence: nothing

        Assert.Equal(HttpStatusCode.NoContent, await NotifyAsync(scene, Ended(call, _meety.Meetings[Reference(call)], "n_2")));
        Assert.Equal("ended", await scene.Alice.StateAsync(call));
        Assert.Equal("meetingOver", (await scene.Alice.GetAsync($"/api/v1/calls/{call}")).Body.GetProperty("call").GetProperty("endReason").GetString());
        Assert.DoesNotContain(_meety.Questions, question => question.Contains(Reference(call), StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConnectionNotifications_LeadToOneReading_AndDuplicatesToNone()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        string left = Notification(call, "connection.left", "n_3", ""","participant":"p_caller","connection":"c_1","reason":"left" """);
        Assert.Equal(HttpStatusCode.NoContent, await NotifyAsync(scene, left));
        await scene.Server.UntilAsync(() => Readings(call) == 1);
        Assert.Equal(HttpStatusCode.NoContent, await NotifyAsync(scene, left));
        Assert.Equal(HttpStatusCode.NoContent, await NotifyAsync(scene, Notification(Guid.NewGuid(), "something.new", "n_4", "")));
        Assert.Equal(HttpStatusCode.NoContent, await NotifyAsync(scene, Notification(call, "connection.joined", "n_5", "", meeting: "m_adhoc")));
        await Task.Delay(1500, Cancelled);
        Assert.Equal(1, Readings(call));
    }

    [Theory]
    [InlineData("wrong secret")]
    [InlineData("wrong key id")]
    [InlineData("too old")]
    [InlineData("from the future")]
    [InlineData("changed body")]
    [InlineData("none")]
    public async Task ForgedOrOldSignature_IsRefused_AndChangesNothing(string what)
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        string body = Ended(call, _meety.Meetings[Reference(call)], "n_6");
        DateTimeOffset now = scene.Clock.GetUtcNow();
        string? signature = what switch
        {
            "wrong secret" => Sign(body, now, secret: Secret + "x"),
            "wrong key id" => Sign(body, now, keyId: "k2"),
            "too old" => Sign(body, now.AddMinutes(-6)),
            "from the future" => Sign(body, now.AddMinutes(6)),
            "changed body" => Sign(body.Replace("n_6", "n_7", StringComparison.Ordinal), now),
            _ => null,
        };
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(scene, body, signature));
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
        Assert.Contains(_logs, line => line.StartsWith("Warning A notification about meetings was refused", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs, line => line.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutASecret_NexusTakesNoNotifications()
    {
        await using Scene scene = await SceneAsync(notifications: false);
        Guid call = await ReadyAsync(scene);
        string body = Ended(call, _meety.Meetings[Reference(call)], "n_8");
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(scene, body, Sign(body, scene.Clock.GetUtcNow())));
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
    }

    [Fact]
    public async Task Cleanup_EndsMeetingsOfCallsThatAreOver_AndOldOrphans_AndNothingElse()
    {
        await using Scene scene = await SceneAsync(cleanup: true);
        Guid over = await ReadyAsync(scene);
        string overOccurrence = _meety.Meetings[Reference(over)];
        await scene.Alice.ActAsync(over, "hang-up");
        await scene.Server.UntilAsync(() => _meety.Ended.ContainsKey(Reference(over)));
        _meety.Meetings[Reference(over)] = overOccurrence; // as if the end had been lost
        _meety.Ended.TryRemove(Reference(over), out _);
        Guid kept = await ReadyAsync(scene);

        Guid oldOrphan = Guid.NewGuid(), youngOrphan = Guid.NewGuid();
        _meety.Meetings[Reference(oldOrphan)] = "o_old";
        _meety.Meetings[Reference(youngOrphan)] = "o_young";
        _meety.CreatedAt[Reference(youngOrphan)] = DateTimeOffset.UtcNow;
        _meety.Meetings["m_adhoc"] = "o_adhoc";
        _meety.Meetings["huddle:1"] = "o_huddle";

        await scene.Server.UntilAsync(() => _meety.Ended.ContainsKey(Reference(over)) && _meety.Ended.ContainsKey(Reference(oldOrphan)));
        await Task.Delay(1000, Cancelled);
        Assert.Equal(
            ((string[])[Reference(kept), Reference(youngOrphan), "huddle:1", "m_adhoc"]).Order(StringComparer.Ordinal),
            _meety.Meetings.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("ready", await scene.Alice.StateAsync(kept));
        Assert.Contains($"DELETE /integration/v1/meetings/{Reference(oldOrphan)}?occurrence=o_old Bearer {FakeMeety.Key} []", _meety.Ends);
    }

    /// <summary>The listing shows an occurrence that is gone by the time it is processed: the status decides.</summary>
    [Fact]
    public async Task StaleListing_IsConfirmedByTheStatus_AndEndsNothing()
    {
        await using Scene scene = await SceneAsync(cleanup: true);
        Guid call = await ReadyAsync(scene);
        _meety.Listed[Reference(call)] = "o_stale";
        await scene.Server.UntilAsync(() => Readings(call) >= 2);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
        Assert.Empty(_meety.Ends);
    }

    /// <summary>One name, one meeting: if another occurrence runs, the call's own is gone.</summary>
    [Fact]
    public async Task AnotherOccurrenceRuns_TheCallEnds_AndTheOtherOccurrenceIsEnded()
    {
        await using Scene scene = await SceneAsync(cleanup: true);
        Guid call = await ReadyAsync(scene);
        _meety.Meetings[Reference(call)] = "o_later";
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) is "ended");
        await scene.Server.UntilAsync(() => _meety.Ends.Contains($"DELETE /integration/v1/meetings/{Reference(call)}?occurrence=o_later Bearer {FakeMeety.Key} []"));
    }

    [Fact]
    public async Task MeetyCannotConfirm_NothingThisRound()
    {
        await using Scene scene = await SceneAsync(cleanup: true);
        Guid call = await ReadyAsync(scene);
        _meety.Listed[Reference(call)] = "o_stale";
        _meety.AnswerQuestion = context => context.Request.Path.Value == "/integration/v1/meetings"
            ? _meety.ListingAsync(context)
            : FakeMeety.Problem(503, "urn:meety:media-unavailable")(context);
        await scene.Server.UntilAsync(() => Readings(call) >= 2);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
        Assert.Empty(_meety.Ends);
    }

    private static string Reference(Guid call) => $"call:{call:N}";

    private int Readings(Guid call) => _meety.Questions.Count(question => question.Contains(Reference(call), StringComparison.Ordinal));

    private static string Notification(Guid call, string type, string id, string fields, string? meeting = null) =>
        $$"""{"id":"{{id}}","type":"{{type}}","occurredAt":"2027-01-01T00:00:00Z","meeting":"{{meeting ?? Reference(call)}}","occurrence":"o_x"{{fields}}}""";

    private static string Ended(Guid call, string occurrence, string id) =>
        $$"""{"id":"{{id}}","type":"meeting.ended","occurredAt":"2027-01-01T00:00:00Z","meeting":"{{Reference(call)}}","occurrence":"{{occurrence}}","reason":"idle"}""";

    private static string Sign(string body, DateTimeOffset at, string secret = Secret, string keyId = KeyId)
    {
        long seconds = at.ToUnixTimeSeconds();
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{seconds}.{body}"));
        return $"t={seconds},k={keyId},v1={Convert.ToHexStringLower(mac)}";
    }

    private static Task<HttpStatusCode> NotifyAsync(Scene scene, string body) => PostAsync(scene, body, Sign(body, scene.Clock.GetUtcNow()));

    private static async Task<HttpStatusCode> PostAsync(Scene scene, string body, string? signature)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(MeetyNotificationEndpoints.Path, UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (signature is not null)
        {
            request.Headers.TryAddWithoutValidation(MeetyNotifications.SignatureHeader, signature);
        }

        using HttpResponseMessage response = await scene.Server.Client.SendAsync(request, Cancelled);
        return response.StatusCode;
    }

    private static async Task<Guid> ReadyAsync(Scene scene)
    {
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, "accept")).Status);
        await scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) is "ready");
        return call;
    }

    private async Task<Scene> SceneAsync(bool notifications = true, bool cleanup = false) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            _meety.Configure(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
            if (notifications)
            {
                builder.Configuration.AddInMemoryCollection([new("Nexus:Meety:NotificationSecret", Secret), new("Nexus:Meety:NotificationKeyId", KeyId)]);
            }

            // Only what a notification asks for, unless the cleanup is the question.
            builder.Services.AddSingleton(new WatchTimes { Between = TimeSpan.FromHours(1) });
            builder.Services.AddSingleton(cleanup ? new CleanupTimes { Between = TimeSpan.FromMilliseconds(200) } : new CleanupTimes { Between = TimeSpan.FromHours(1) });
            builder.Services.AddSingleton(new MeetingEndTimes { Round = TimeSpan.FromMilliseconds(200) });
            builder.Logging.AddProvider(new LogCollector(_logs));
        });
}
