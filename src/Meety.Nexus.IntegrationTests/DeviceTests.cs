using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What users do with their own devices, and that a removed one is out at once.</summary>
public sealed class DeviceTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SecondDevice_SignsInWithACodeFromTheFirst_AndBothRing()
    {
        await using Scene scene = await SceneAsync();
        await using Listener first = await scene.Bob.ListenAsync();
        long before = await scene.Bob.RevisionAsync();
        Accounts.Answer code = await scene.Bob.PostAsync("/api/v1/devices/codes");
        Assert.Equal((HttpStatusCode.Created, 600), (code.Status, code.Body.GetProperty("secondsLeft").GetInt32()));
        string text = code.Body.GetProperty("code").GetString()!;
        Assert.Equal($"{RunningServer.Origin}/#code={text}", code.Body.GetProperty("url").GetString());

        Accounts.Answer enrolled = await scene.Server.EnrolAsync(text, "Phone");
        Assert.Equal((HttpStatusCode.Created, "Bob Berg"), (enrolled.Status, enrolled.Body.GetProperty("user").GetProperty("displayName").GetString()));
        await first.UntilRevisionAsync(before + 1); // The first device can show the new one at once.
        Device phone = scene.Bob with { Token = enrolled.Body.GetProperty("token").GetString()! };
        await using Listener second = await phone.ListenAsync();

        JsonElement[] devices = await DevicesAsync(scene.Bob);
        Assert.Equal(["Phone", "Test device"], devices.Select(Name));
        Assert.Equal([false, true], devices.Select(device => device.GetProperty("current").GetBoolean()));
        Assert.All(devices, device => Assert.True(device.GetProperty("connected").GetBoolean()));
        Assert.False(Assert.Single(await DevicesAsync(scene.Alice)).GetProperty("connected").GetBoolean());

        await scene.Alice.CallAsync(scene.Bob);
        await first.UntilRevisionAsync(before + 2);
        await second.UntilRevisionAsync(before + 2);
        Assert.Equal(("connecting", "connecting"), (await scene.Bob.StateAsync(), await phone.StateAsync()));
    }

    [Fact]
    public async Task OwnCode_ExpiresSoon_AndReplacesTheOneFromTheOperator()
    {
        await using Scene scene = await SceneAsync(("CodesPerMinute", "3"));
        string fromOperator = await scene.Server.CreateCodeAsync("alice");
        string own = await CodeAsync(scene.Alice);
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(fromOperator)).Type);
        scene.Clock.Forward(TimeSpan.FromMinutes(10));
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(own)).Type);

        await CodeAsync(scene.Alice);
        await CodeAsync(scene.Alice);
        Assert.Equal(Problems.TooManyRequests, (await scene.Alice.PostAsync("/api/v1/devices/codes")).Type);
        await CodeAsync(scene.Bob); // The limit is for each user.
    }

    [Fact]
    public async Task RemovedDevice_IsOutAtOnce_AndItsCodeToo()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        Guid phoneId = await IdAsync(phone);
        string code = await CodeAsync(phone);
        await using Listener gone = await phone.ListenAsync();
        await using Listener stays = await scene.Alice.ListenAsync();
        long before = await scene.Alice.RevisionAsync();

        Assert.Equal(Problems.DeviceNotFound, (await RemoveAsync(scene.Bob, phoneId)).Type); // Not his.
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(scene.Alice, phoneId)).Status);

        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/v1/me")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.CallAsync(scene.Bob)).Status);
        Assert.Equal(Problems.CodeNotValid, (await scene.Server.EnrolAsync(code)).Type);
        string? last;
        do
        {
            last = await gone.NextAsync();
        }
        while (last is not null);
        await stays.UntilRevisionAsync(before + 1);
        Assert.Equal(Problems.DeviceNotFound, (await RemoveAsync(scene.Alice, phoneId)).Type);
        Assert.Single(await DevicesAsync(scene.Alice));
    }

    [Fact]
    public async Task LastDeviceSignsOut_AndTheOperatorLetsTheUserBackIn()
    {
        await using Scene scene = await SceneAsync();
        await scene.Server.CreateUserAsync("dora");
        string cookie = CookieOf(await scene.Server.EnrolAsync(await scene.Server.CreateCodeAsync("dora"), origin: RunningServer.Origin));

        Accounts.Answer foreign = await scene.Server.SendAsync(HttpMethod.Delete, "/api/v1/devices/current", origin: "https://evil.test", cookie: cookie);
        Assert.Equal(Problems.ForeignOrigin, foreign.Type);
        Accounts.Answer signedOut = await scene.Server.SendAsync(HttpMethod.Delete, "/api/v1/devices/current", origin: RunningServer.Origin, cookie: cookie);
        Assert.Equal(HttpStatusCode.NoContent, signedOut.Status);
        Assert.StartsWith("__Host-nexus-device=; max-age=0;", Assert.Single(signedOut.Headers.GetValues("Set-Cookie")), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Server.SendAsync(HttpMethod.Get, "/api/v1/me", cookie: cookie)).Status);

        string code = await scene.Server.CreateCodeAsync("dora");
        Assert.Equal(HttpStatusCode.Created, (await scene.Server.EnrolAsync(code, origin: RunningServer.Origin, cookie: cookie)).Status);
    }

    [Fact]
    public async Task Rename_IsSeenByTheOtherDevices()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        long before = await scene.Alice.RevisionAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await RenameAsync(scene.Alice, await IdAsync(phone), " My phone ")).Status);
        Assert.Equal(["My phone", "Test device"], (await DevicesAsync(phone)).Select(Name));
        Assert.Equal(before + 1, await phone.RevisionAsync());
        Assert.Equal(Problems.InvalidName, (await RenameAsync(scene.Alice, await IdAsync(phone), " ")).Type);
        Assert.Equal(Problems.DeviceNotFound, (await RenameAsync(scene.Bob, await IdAsync(phone), "Mine")).Type);
    }

    [Fact]
    public async Task LastContact_ComesFromRequestsAndOpenStreams_AtMostOnceAnHour()
    {
        await using Scene scene = await SceneAsync();
        DeviceContacts contacts = scene.Server.Services.GetRequiredService<DeviceContacts>();
        await using Listener listener = await scene.Alice.ListenAsync();
        DateTimeOffset alice = await ContactAsync(scene.Alice);
        DateTimeOffset bob = await ContactAsync(scene.Bob);
        await contacts.WriteAsync(Cancelled);
        Assert.Equal(alice, await ContactAsync(scene.Alice)); // She has only just signed in.

        scene.Clock.Forward(TimeSpan.FromHours(2));
        await contacts.WriteAsync(Cancelled); // Alice's stream is open. Bob's requests were noted above, before the write.
        Assert.True(await StoredContactAsync(scene, scene.Alice) >= alice.AddHours(2));
        scene.Clock.Forward(TimeSpan.FromMinutes(30));
        DateTimeOffset written = await ContactAsync(scene.Alice);
        await contacts.WriteAsync(Cancelled);
        Assert.Equal(written, await ContactAsync(scene.Alice));

        scene.Clock.Forward(TimeSpan.FromHours(2));
        await contacts.WriteAsync(Cancelled);
        bob = await StoredContactAsync(scene, scene.Bob);
        scene.Clock.Forward(TimeSpan.FromHours(2));
        await contacts.WriteAsync(Cancelled);
        Assert.Equal(bob, await StoredContactAsync(scene, scene.Bob)); // Without a request and a stream there is no contact.
        await scene.Bob.GetAsync("/api/v1/me");
        await contacts.WriteAsync(Cancelled);
        Assert.True(await StoredContactAsync(scene, scene.Bob) > bob);
    }

    /// <param name="action">What the phone does while its user removes it.</param>
    /// <param name="removedFirst">Whether the removal comes first.</param>
    [Theory]
    [InlineData("accept", true)]
    [InlineData("accept", false)]
    [InlineData("start", true)]
    [InlineData("start", false)]
    [InlineData("code", true)]
    [InlineData("code", false)]
    [InlineData("remove", true)]
    [InlineData("remove", false)]
    [InlineData("join", true)]
    [InlineData("join", false)]
    [InlineData("settings", true)]
    [InlineData("settings", false)]
    public async Task DeviceIsRemovedWhileItActs_TheActionHappenedBeforeOrNotAtAll(string action, bool removedFirst)
    {
        await using Scene scene = await SceneAsync(background: false);

        // Users are locked in the order of their IDs. So whoever comes first holds the own lock while waiting for the other person.
        (Device me, string login, Device other) = string.CompareOrdinal($"{scene.Alice.User}", $"{scene.Bob.User}") < 0
            ? (scene.Alice, "alice", scene.Bob)
            : (scene.Bob, "bob", scene.Alice);
        Device phone = await scene.SecondDeviceAsync(login, me);
        Guid phoneId = await IdAsync(phone);
        Guid third = await IdAsync(await scene.SecondDeviceAsync(login, me));
        Guid call = action is "accept" or "join" ? Id(await other.CallAsync(me)) : Guid.Empty;
        if (action is "join")
        {
            await phone.ActAsync(call, "accept");
            await scene.MakeReadyAsync(call);
        }

        (Accounts.Answer removal, Accounts.Answer acted) = await AtOnceAsync(
            scene, !removedFirst && call != Guid.Empty ? other : me, removedFirst, () => RemoveAsync(me, phoneId), () => action switch
            {
                "accept" => phone.ActAsync(call, "accept"),
                "start" => phone.CallAsync(scene.Carol),
                "code" => phone.PostAsync("/api/v1/devices/codes"),
                "remove" => RemoveAsync(phone, third),
                "join" => phone.ActAsync(call, "join"),
                _ => scene.Server.SendAsync(HttpMethod.Patch, "/api/v1/settings", new { settings = new { a = "1" } }, phone.Token),
            });

        Assert.Equal(HttpStatusCode.NoContent, removal.Status);
        // A join looks again after Meety's answer, so a device that is removed meanwhile gets no link.
        Assert.Equal(removedFirst || action is "join", acted.Status == HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/v1/me")).Status);
        string? state = await me.StateAsync();
        switch (action)
        {
            case "accept":
                Assert.Equal(removedFirst ? "connecting" : "provisioning", state);
                break;
            case "start":
                Assert.Equal(removedFirst ? null : "connecting", state);
                break;
            case "code":
                Assert.Equal(0L, await scene.CountAsync("codes")); // Also a code from before is gone.
                break;
            case "remove":
                Assert.Equal(removedFirst ? 2 : 1, (await DevicesAsync(me)).Length);
                break;
            case "join":
                // The user can still hang up with another device.
                Assert.Equal("ready", state);
                Assert.Equal(HttpStatusCode.OK, (await me.ActAsync(call, "hang-up")).Status);
                break;
            default:
                Assert.Equal(removedFirst ? 0L : 1L, await scene.CountAsync("user_settings"));
                break;
        }
    }

    /// <summary>A code is used at the moment at which its user signs a device out: then it is either too late,
    /// or there is one more device that the user sees in the list.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CodeIsUsedWhileADeviceIsRemoved(bool removedFirst)
    {
        await using Scene scene = await SceneAsync(background: false);
        Guid phone = await IdAsync(await scene.SecondDeviceAsync("alice", scene.Alice));
        string code = await CodeAsync(scene.Alice);
        (Accounts.Answer removal, Accounts.Answer enrolled) = await AtOnceAsync(
            scene, scene.Alice, removedFirst, () => RemoveAsync(scene.Alice, phone), () => scene.Server.EnrolAsync(code));
        Assert.Equal(HttpStatusCode.NoContent, removal.Status);
        Assert.Equal(removedFirst ? HttpStatusCode.BadRequest : HttpStatusCode.Created, enrolled.Status);
        Assert.Equal((removedFirst ? 1 : 2, 0L), ((await DevicesAsync(scene.Alice)).Length, await scene.CountAsync("codes")));
    }

    [Fact]
    public async Task StreamsThatOpenWhileTheDeviceIsRemoved_AllEnd()
    {
        await using Scene scene = await SceneAsync();
        for (int round = 0; round < 10; round++)
        {
            Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
            Guid id = await IdAsync(phone);
            Task<HttpStatusCode>[] streams = [.. Enumerable.Range(0, 6).Select(number => StreamUntilItEndsAsync(phone, number))];
            Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(scene.Alice, id)).Status);
            Assert.All(await Task.WhenAll(streams), status => Assert.True(status is HttpStatusCode.OK or HttpStatusCode.Unauthorized));
        }

        static async Task<HttpStatusCode> StreamUntilItEndsAsync(Device device, int number)
        {
            HttpStatusCode status = HttpStatusCode.OK;
            await Task.Delay(number, Cancelled);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancelled);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/v1/events", UriKind.Relative));
            request.Headers.Authorization = new("Bearer", device.Token);
            try
            {
                using HttpResponseMessage response = await device.Server.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                status = response.StatusCode;
                await (await response.Content.ReadAsStreamAsync(limit.Token)).CopyToAsync(Stream.Null, limit.Token);
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException { InnerException: IOException })
            {
                // The end came while something was being written, perhaps the very beginning. Whoever tries again is refused.
            }

            return status;
        }
    }

    /// <summary>Both requests run at the same time and get the lock in the wanted order.</summary>
    private static async Task<(Accounts.Answer Removal, Accounts.Answer Acted)> AtOnceAsync(
        Scene scene, Device held, bool removedFirst, Func<Task<Accounts.Answer>> remove, Func<Task<Accounts.Answer>> act)
    {
        Task<Accounts.Answer>[] requests = [];
        await scene.Server.Changes.RunAsync([held.User], async _ =>
        {
            Task<Accounts.Answer> first = (removedFirst ? remove : act)();
            await scene.UntilSomebodyWaitsAsync();
            Task<Accounts.Answer> second = (removedFirst ? act : remove)();
            await scene.UntilSomebodyWaitsAsync(2);
            requests = removedFirst ? [first, second] : [second, first];
            return true;
        }, Cancelled);
        return (await requests[0], await requests[1]);
    }

    private static Task<Accounts.Answer> RemoveAsync(Device device, Guid id) =>
        device.Server.SendAsync(HttpMethod.Delete, $"/api/v1/devices/{id}", token: device.Token);

    private static Task<Accounts.Answer> RenameAsync(Device device, Guid id, string name) =>
        device.Server.SendAsync(HttpMethod.Patch, $"/api/v1/devices/{id}", new { name }, device.Token);

    private static async Task<string> CodeAsync(Device device)
    {
        Accounts.Answer answer = await device.PostAsync("/api/v1/devices/codes");
        Assert.Equal(HttpStatusCode.Created, answer.Status);
        return answer.Body.GetProperty("code").GetString()!;
    }

    private static async Task<JsonElement[]> DevicesAsync(Device device) =>
        [.. (await device.GetAsync("/api/v1/devices")).Body.GetProperty("devices").EnumerateArray()];

    private static async Task<Guid> IdAsync(Device device) => (await device.GetAsync("/api/v1/me")).Body.GetProperty("device").GetProperty("id").GetGuid();

    private static async Task<DateTimeOffset> ContactAsync(Device device) =>
        Assert.Single(await DevicesAsync(device)).GetProperty("lastContactAt").GetDateTimeOffset();

    private static async Task<DateTimeOffset> StoredContactAsync(Scene scene, Device device) =>
        await PostgresServer.ReadAsync<DateTime>(scene.Connection, $"SELECT last_contact_at FROM devices WHERE user_id = '{device.User}'");

    private static string? Name(JsonElement device) => device.GetProperty("name").GetString();

    private static Guid Id(Accounts.Answer answer) => answer.Body.GetProperty("call").GetProperty("id").GetGuid();

    private static string CookieOf(Accounts.Answer enrolled) => Assert.Single(enrolled.Headers.GetValues("Set-Cookie")).Split(';')[0];

    private Task<Scene> SceneAsync(params (string Limit, string Value)[] limits) => SceneAsync(true, limits);

    private async Task<Scene> SceneAsync(bool background, params (string Limit, string Value)[] limits) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            if (!background)
            {
                RunningServer.WithoutBackgroundWork(builder);
            }

            builder.Configuration.AddInMemoryCollection(
                [new("Nexus:Accounts:EnrolmentsPerMinute", "100"), .. limits.Select(limit => new KeyValuePair<string, string?>($"Nexus:Accounts:{limit.Limit}", limit.Value))]);
        });
}
