using System.Collections.Concurrent;
using System.Net;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Entering a meeting without its link, under the same conditions as with it.</summary>
public sealed class MediaCredentialsTests(PostgresServer postgres) : IAsyncLifetime
{
    private const string Credentials = "media-credentials";

    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task ReadyCall_GivesCredentials_OnlyToTheTwoDevices()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        Guid call = await ReadyAsync(scene);

        foreach (Device device in (Device[])[scene.Alice, scene.Bob, scene.Alice])
        {
            Accounts.Answer given = await device.ActAsync(call, Credentials);
            Assert.Equal(HttpStatusCode.OK, given.Status);
            Assert.Equal($$"""{"serverUrl":"wss://rtc.test","accessToken":"{{FakeMeety.Token}}","expiresInSeconds":300}""", given.Body.GetRawText());
            Assert.True(given.Headers.CacheControl?.NoStore);
        }

        Accounts.Answer elsewhere = await phone.ActAsync(call, Credentials);
        Assert.Equal((HttpStatusCode.Conflict, Problems.OnAnotherDevice), (elsewhere.Status, elsewhere.Type));
        Accounts.Answer stranger = await scene.Carol.ActAsync(call, Credentials);
        Assert.Equal((HttpStatusCode.NotFound, Problems.CallNotFound), (stranger.Status, stranger.Type));

        // Each request is a connection of its own. The call still has its one meeting.
        string path = $"POST /integration/v1/meetings/call:{call:N}/admissions Bearer {FakeMeety.Key} ";
        string alice = path + """[{"deliver":"credentials","participant":"caller","displayName":"Alice Ahl"}]""";
        Assert.Equal([alice, path + """[{"deliver":"credentials","participant":"recipient","displayName":"Bob Berg"}]""", alice], _meety.CredentialRequests);
        Assert.Single(_meety.Requests);
        AssertNothingSecretInLogs();
    }

    /// <summary>Both ways into the meeting follow the same rules, in every state and for every device.</summary>
    [Fact]
    public async Task WhereTheLinkIsRefused_CredentialsAreRefusedInTheSameWay()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);

        Guid call = await CallAsync(scene);
        await AssertSameAsync(call, "connecting");
        await scene.Bob.ActAsync(call, "ringing");
        await AssertSameAsync(call, "ringing");
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await scene.Bob.ActAsync(call, "accept");
        await AssertSameAsync(call, "provisioning");
        Assert.Empty(_meety.CredentialRequests);

        release.SetResult();
        await UntilAsync(scene, call, "ready");
        await AssertSameAsync(call, "ready");
        Assert.Equal(4, _meety.CredentialRequests.Count); // a link and credentials each, not for the other device and the stranger

        await scene.Bob.ActAsync(call, "hang-up");
        await AssertSameAsync(call, "ended");
        Guid declined = await CallAsync(scene);
        await scene.Bob.ActAsync(declined, "decline");
        await AssertSameAsync(declined, "declined");
        _meety.Answer = FakeMeety.Problem(401, "urn:meety:api-key-invalid");
        Guid failed = await CallAsync(scene);
        await scene.Bob.ActAsync(failed, "accept");
        await UntilAsync(scene, failed, "failed");
        await AssertSameAsync(failed, "failed");
        await AssertSameAsync(Guid.NewGuid(), null);
        Assert.Equal(4, _meety.CredentialRequests.Count);

        async Task AssertSameAsync(Guid id, string? state)
        {
            if (state is not null)
            {
                Assert.Equal(state, await scene.Alice.StateAsync(id));
            }

            foreach (Device device in (Device[])[scene.Alice, scene.Bob, phone, scene.Carol])
            {
                Accounts.Answer link = await device.ActAsync(id, "join");
                Accounts.Answer credentials = await device.ActAsync(id, Credentials);
                Assert.Equal((link.Status, link.Type), (credentials.Status, credentials.Type));
                Assert.Equal(state is "ready" && (device == scene.Alice || device == scene.Bob), credentials.Status is HttpStatusCode.OK);
            }
        }
    }

    [Theory]
    [InlineData("the other one hangs up", HttpStatusCode.Conflict, Problems.CallMovedOn)]
    [InlineData("the device is signed out", HttpStatusCode.Unauthorized, Problems.SignInRequired)]
    [InlineData("the user is disabled", HttpStatusCode.Unauthorized, Problems.SignInRequired)]
    public async Task WhatHappensWhileMeetyAnswers_Counts(string what, HttpStatusCode status, string problem)
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.AnswerCredentials = async context =>
        {
            await release.Task;
            await FakeMeety.Credentials()(context);
        };
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        Task<Accounts.Answer> asked = scene.Bob.ActAsync(call, Credentials);
        await scene.Server.UntilAsync(() => !_meety.CredentialRequests.IsEmpty);
        switch (what)
        {
            case "the other one hangs up": // Nobody waits for Meety.
                Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "hang-up")).Status);
                break;
            case "the device is signed out":
                await scene.Server.SendAsync(HttpMethod.Delete, "/api/v1/devices/current", token: scene.Bob.Token);
                break;
            case "the user is disabled":
                Assert.Equal(0, (await scene.Server.CommandAsync("user", "disable", "bob")).ExitCode);
                break;
        }

        release.SetResult();
        Accounts.Answer refused = await asked;
        Assert.Equal((status, problem), (refused.Status, refused.Type));
        Assert.DoesNotContain(FakeMeety.Token, refused.Body.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>The call goes on, so the client can ask again or open the link.</summary>
    [Fact]
    public async Task MeetyGivesNone_TheCallIsStillReady()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        foreach ((int status, string? type, string problem, string? level) in ((int, string?, string, string?)[])
        [
            (503, "urn:meety:server-busy", Problems.Busy, null),
            (503, "urn:meety:media-unavailable", Problems.Unavailable, "Warning"),
            (500, null, Problems.Unavailable, "Warning"),
            (404, "urn:meety:conference-not-found", Problems.Unavailable, "Warning"),
            (409, "urn:meety:conference-full", Problems.Unavailable, "Warning"),
            (404, null, Problems.Unavailable, "Error"), // older than this request
            (401, "urn:meety:api-key-invalid", Problems.Unavailable, "Error"),
            (400, "urn:meety:invalid-participant", Problems.Unavailable, "Error"),
            (302, null, Problems.Unavailable, "Error"),
        ])
        {
            _logs.Clear();
            _meety.CredentialRequests.Clear();
            _meety.AnswerCredentials = FakeMeety.Problem(status, type, retryAfter: 1);
            await AssertNoneAsync(scene, call, problem);
            Assert.Single(_meety.CredentialRequests); // The client decides whether to repeat.
            string[] told = [.. _logs.Where(line => line.Contains("Meety lets nobody in", StringComparison.Ordinal) || line.Contains("Meety refuses admissions", StringComparison.Ordinal))];
            Assert.Equal(level is null ? 0 : 1, told.Length);
            Assert.All(told, line => Assert.True(line.StartsWith($"{level} Meety", StringComparison.Ordinal) && line.Contains($"(status {status})", StringComparison.Ordinal), line));
            AssertNothingSecretInLogs();
        }

        _meety.AnswerCredentials = null;
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, Credentials)).Status);
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "join")).Status);
    }

    [Fact]
    public async Task CredentialsThatAreOfNoUse_AreNotHandedOut()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        foreach ((string? server, string? token, int? seconds) in ((string?, string?, int?)[])
        [
            ("ws://rtc.test", FakeMeety.Token, 300), ("https://rtc.test", FakeMeety.Token, 300), ("wss://somebody@rtc.test", FakeMeety.Token, 300),
            ("rtc.test", FakeMeety.Token, 300), (null, FakeMeety.Token, 300),
            ("wss://rtc.test", null, 300), ("wss://rtc.test", string.Empty, 300), ("wss://rtc.test", FakeMeety.Token, null),
        ])
        {
            _logs.Clear();
            _meety.AnswerCredentials = FakeMeety.Credentials(server, token, seconds);
            await AssertNoneAsync(scene, call, Problems.Unavailable);
            Assert.Contains(_logs, line => line.StartsWith("Error Meety answered with an admission", StringComparison.Ordinal));
            AssertNothingSecretInLogs();
        }
    }

    [Fact]
    public async Task MeetyIsAway_TheCallIsStillReady()
    {
        _meety.AnswerCredentials = context =>
        {
            context.Abort();
            return Task.CompletedTask;
        };
        await using Scene scene = await SceneAsync();
        await AssertNoneAsync(scene, await ReadyAsync(scene), Problems.Unavailable);
        Assert.Contains(_logs, line => line.StartsWith("Warning Meety cannot be reached", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ClientThatRepeatsWithoutAPause_IsStopped_AndOnlyItself()
    {
        await using Scene scene = await SceneAsync();
        Guid call = await ReadyAsync(scene);
        // One after the other: 31 at once wait for the same lock, and on a busy machine some answer "busy" instead.
        List<Accounts.Answer> answers = [];
        for (int i = 0; i < 31; i++)
        {
            answers.Add(await scene.Alice.ActAsync(call, Credentials));
        }

        Accounts.Answer refused = Assert.Single(answers, answer => answer.Status is not HttpStatusCode.OK);
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), (refused.Status, refused.Type));
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(call, Credentials)).Status);
    }

    private static async Task AssertNoneAsync(Scene scene, Guid call, string problem)
    {
        Accounts.Answer refused = await scene.Alice.ActAsync(call, Credentials);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, problem), (refused.Status, refused.Type));
        Assert.NotNull(refused.Headers.RetryAfter);
        Assert.Equal("ready", await scene.Alice.StateAsync(call));
    }

    private static async Task<Guid> CallAsync(Scene scene) =>
        (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();

    private static async Task<Guid> ReadyAsync(Scene scene)
    {
        Guid id = await CallAsync(scene);
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "accept")).Status);
        await UntilAsync(scene, id, "ready");
        return id;
    }

    private static Task UntilAsync(Scene scene, Guid call, string state) =>
        scene.Server.UntilAsync(async () => await scene.Alice.StateAsync(call) == state);

    private void AssertNothingSecretInLogs() =>
        Assert.All((string[])[FakeMeety.Key, FakeMeety.Token, FakeMeety.Admission], secret => Assert.DoesNotContain(_logs, line => line.Contains(secret, StringComparison.Ordinal)));

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
    {
        _meety.Configure(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
        builder.Logging.AddProvider(new LogCollector(_logs));
    });
}
