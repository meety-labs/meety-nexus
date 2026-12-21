using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Invitations: administrators make them, a person makes one account with each.</summary>
public sealed class InvitationTests(PostgresServer postgres)
{
    private const string Dave = "dave@example.test";

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Invitation_HasLinkAndQrCode_AndMakesOneAccount()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        AdminPage.Answer created = await page.SendAsync(HttpMethod.Post, "invitations", new { note = "Dave from sales" });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        string code = created.Body.GetProperty("code").GetString()!;
        Assert.Equal($"{RunningServer.Origin}/#invite={code}", created.Body.GetProperty("url").GetString());
        Assert.StartsWith("data:image/png;base64,iVBOR", created.Body.GetProperty("qrCode").GetString(), StringComparison.Ordinal);
        JsonElement invitation = created.Body.GetProperty("invitation");
        Assert.Equal("open", invitation.GetProperty("state").GetString());
        Assert.InRange(invitation.GetProperty("expiresAt").GetDateTimeOffset() - scene.Clock.GetUtcNow(), TimeSpan.FromHours(71.9), TimeSpan.FromHours(72));

        Accounts.Answer check = await CheckAsync(scene, code);
        Assert.Equal((HttpStatusCode.OK, JsonValueKind.Null), (check.Status, check.Body.GetProperty("email").ValueKind));

        Accounts.Answer made = await RegisterAsync(scene, code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal), "dave", "Dave Dahl");
        Assert.Equal(HttpStatusCode.Created, made.Status);
        Accounts.Answer me = await scene.Server.SendAsync(HttpMethod.Get, "/api/v1/me", token: made.Body.GetProperty("token").GetString());
        Assert.Equal(("dave", "Dave Dahl"), (me.Body.GetProperty("user").GetProperty("loginName").GetString(), me.Body.GetProperty("user").GetProperty("displayName").GetString()));
        Assert.Equal("Phone", me.Body.GetProperty("device").GetProperty("name").GetString());

        // Once.
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await RegisterAsync(scene, code, "dave2")));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await CheckAsync(scene, code)));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(code))); // Not a code to sign in.

        JsonElement listed = (await page.GetAsync("invitations")).Body;
        Assert.Equal(72, listed.GetProperty("defaultHours").GetInt32());
        JsonElement used = Assert.Single(listed.GetProperty("invitations").EnumerateArray());
        Assert.Equal(("used", "dave", "Dave from sales"), (used.GetProperty("state").GetString(), used.GetProperty("loginName").GetString(), used.GetProperty("note").GetString()));
        Assert.Equal((HttpStatusCode.Conflict, Problems.InvitationUsed), Short(await page.SendAsync(HttpMethod.Delete, $"invitations/{used.GetProperty("id").GetGuid()}")));
        string audit = (await page.GetAsync("audit")).Body.GetRawText();
        Assert.Contains("\"createInvitation\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"register\"", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(code, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Names_AreChecked_AndATakenOneLeavesTheInvitationOpen()
    {
        await using Scene scene = await SceneAsync();
        string code = await InviteAsync(scene);
        Assert.Equal((HttpStatusCode.Conflict, Problems.LoginNameTaken), Short(await RegisterAsync(scene, code, "ALICE")));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidName), Short(await RegisterAsync(scene, code, "a b")));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidName), Short(await RegisterAsync(scene, code, "dave", device: " ")));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await RegisterAsync(scene, "ABCD-EFGH-JKMN", "dave")));

        // A browser gets a cookie and no token; a signed-in browser has to sign out first.
        Accounts.Answer made = await scene.Server.SendAsync(
            HttpMethod.Post, "/api/v1/accounts", new { code, loginName = "Dave", deviceName = "Laptop" }, origin: RunningServer.Origin);
        Assert.Equal(HttpStatusCode.Created, made.Status);
        Assert.False(made.Body.TryGetProperty("token", out _));
        Assert.Equal("Dave", made.Body.GetProperty("user").GetProperty("displayName").GetString()); // The login name, as it was written.
        string cookie = made.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        Assert.Equal((HttpStatusCode.Conflict, Problems.AlreadySignedIn), Short(await scene.Server.SendAsync(
            HttpMethod.Post, "/api/v1/accounts", new { code = await InviteAsync(scene), loginName = "erin", deviceName = "Laptop" }, origin: RunningServer.Origin, cookie: cookie)));
    }

    [Fact]
    public async Task LostAnswer_SameTokenAgain_GivesTheSameDevice()
    {
        await using Scene scene = await SceneAsync();
        string code = await InviteAsync(scene);
        string token = Convert.ToBase64String(new byte[32]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Accounts.Answer first = await RegisterAsync(scene, code, "dave", token: token);
        Accounts.Answer again = await RegisterAsync(scene, code, "dave", token: token);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (first.Status, again.Status));
        Assert.Equal(first.Body.GetProperty("device").GetProperty("id").GetGuid(), again.Body.GetProperty("device").GetProperty("id").GetGuid());
        Assert.Equal(1L, await PostgresServer.ReadAsync<long>(scene.Connection, "SELECT count(*) FROM users WHERE login_key = 'dave'"));
    }

    [Fact]
    public async Task TwoAtOnce_WithOneInvitation_MakeOneAccount()
    {
        await using Scene scene = await SceneAsync();
        string code = await InviteAsync(scene);
        Accounts.Answer[] answers = await Task.WhenAll(RegisterAsync(scene, code, "dave"), RegisterAsync(scene, code, "erin"));
        Assert.Single(answers, answer => answer.Status == HttpStatusCode.Created);
        Assert.Single(answers, answer => Short(answer) == (HttpStatusCode.BadRequest, Problems.CodeNotValid));
    }

    [Fact]
    public async Task End_IsChosenWithinLimits_AndAfterItTheInvitationIsOver()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        DateTimeOffset now = scene.Clock.GetUtcNow();
        Assert.Equal(Problems.InvalidExpiry, (await page.SendAsync(HttpMethod.Post, "invitations", new { expiresAt = now.AddMinutes(5) })).Type);
        Assert.Equal(Problems.InvalidExpiry, (await page.SendAsync(HttpMethod.Post, "invitations", new { expiresAt = now.AddDays(31) })).Type);
        Assert.Equal(Problems.InvalidName, (await page.SendAsync(HttpMethod.Post, "invitations", new { note = new string('x', 65) })).Type);

        AdminPage.Answer created = await page.SendAsync(HttpMethod.Post, "invitations", new { expiresAt = now.AddHours(2).ToOffset(TimeSpan.FromHours(5)) });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal(now.AddHours(2), created.Body.GetProperty("invitation").GetProperty("expiresAt").GetDateTimeOffset());
        string code = created.Body.GetProperty("code").GetString()!;
        scene.Clock.Forward(TimeSpan.FromHours(2));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await CheckAsync(scene, code)));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await RegisterAsync(scene, code, "dave")));
        Assert.Contains("expired", await DoAsync(scene, "invitation", "list"), StringComparison.Ordinal);

        // Housekeeping deletes it 30 days later.
        Housekeeping housekeeping = ActivatorUtilities.CreateInstance<Housekeeping>(scene.Server.Services);
        scene.Clock.Forward(TimeSpan.FromDays(29));
        await housekeeping.CleanAsync(Cancelled);
        Assert.Equal(1L, await scene.CountAsync("invitations"));
        scene.Clock.Forward(TimeSpan.FromDays(1.1));
        await housekeeping.CleanAsync(Cancelled);
        Assert.Equal(0L, await scene.CountAsync("invitations"));
    }

    [Fact]
    public async Task Withdrawn_AndAfterRevokeAll_InvitationsDoNotWork()
    {
        await using Scene scene = await SceneAsync();
        (int exitCode, string output, string error) = await scene.Server.CommandAsync("invitation", "create", "--hours", "5", "--note", "Erin");
        Assert.Equal((0, string.Empty), (exitCode, error));
        string code = output.Split('\n')[0].Split(": ")[1].Trim();
        string listed = await DoAsync(scene, "invitation", "list");
        Assert.Contains("open until", listed, StringComparison.Ordinal);
        Assert.Contains("(Erin)", listed, StringComparison.Ordinal);
        string id = listed.Split(' ')[0];

        await DoAsync(scene, "invitation", "withdraw", id);
        await DoAsync(scene, "invitation", "withdraw", id); // Again: nothing changes.
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await RegisterAsync(scene, code, "erin")));
        Assert.Contains("withdrawn", await DoAsync(scene, "invitation", "list"), StringComparison.Ordinal);
        Assert.Contains("--hours is a whole number", (await scene.Server.CommandAsync("invitation", "create", "--hours", "0")).Error, StringComparison.Ordinal);
        Assert.Contains("invitation list shows them", (await scene.Server.CommandAsync("invitation", "withdraw", "dave")).Error, StringComparison.Ordinal);

        string open = await InviteAsync(scene);
        Assert.StartsWith("Signed out 3 devices of 3 users and withdrew 1 invitations.", await DoAsync(scene, "revoke-all", "--yes"), StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await CheckAsync(scene, open)));
    }

    [Fact]
    public async Task ByMail_WithLinkAndQrCode_TheAccountGetsTheAddress()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail.Configure);
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        Assert.True((await page.GetAsync("invitations")).Body.GetProperty("mail").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, (await page.SendAsync(HttpMethod.Post, "invitations", new { email = Dave })).Status);
        string first = await mail.CodeAsync(Dave);

        // A new invitation to the same address replaces the one from before.
        AdminPage.Answer second = await page.SendAsync(HttpMethod.Post, "invitations", new { email = Dave.ToUpperInvariant() });
        string text = await mail.MailAsync(Dave.ToUpperInvariant());
        string code = second.Body.GetProperty("code").GetString()!;
        Assert.Contains(code, text, StringComparison.Ordinal);
        Assert.Contains("You are invited to Meety Nexus", text, StringComparison.Ordinal);
        Assert.Contains("Content-Type: image/png", text, StringComparison.Ordinal);
        Assert.Contains("invitation.png", text, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await CheckAsync(scene, first)));
        Assert.Equal(Dave.ToUpperInvariant(), (await CheckAsync(scene, code)).Body.GetProperty("email").GetString());

        Accounts.Answer made = await RegisterAsync(scene, code, "dave");
        Assert.Equal(HttpStatusCode.Created, made.Status);
        Accounts.Answer email = await scene.Server.SendAsync(HttpMethod.Get, "/api/v1/account", token: made.Body.GetProperty("token").GetString());
        Assert.Equal(Dave.ToUpperInvariant(), email.Body.GetProperty("email").GetString());

        // An address that belongs to somebody is refused; one taken after the invitation leaves the account without it.
        Assert.Equal((HttpStatusCode.Conflict, Problems.EmailTaken), Short(await page.SendAsync(HttpMethod.Post, "invitations", new { email = Dave })));
        Assert.Equal(HttpStatusCode.Created, (await page.SendAsync(HttpMethod.Post, "invitations", new { email = "erin@example.test" })).Status);
        string late = await mail.CodeAsync("erin@example.test");
        Assert.Equal(HttpStatusCode.OK, (await page.SendAsync(HttpMethod.Patch, $"users/{scene.Bob.User}", new { email = "erin@example.test" })).Status);
        Accounts.Answer erin = await RegisterAsync(scene, late, "erin");
        Assert.Equal(HttpStatusCode.Created, erin.Status);
        Assert.Equal(JsonValueKind.Null, (await scene.Server.SendAsync(HttpMethod.Get, "/api/v1/account", token: erin.Body.GetProperty("token").GetString())).Body.GetProperty("email").ValueKind);
        Assert.Equal(Problems.InvalidEmail, (await page.SendAsync(HttpMethod.Post, "invitations", new { email = "erin" })).Type);
    }

    [Fact]
    public async Task ByMail_WithoutMailServer_IsRefused()
    {
        await using Scene scene = await SceneAsync();
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        Assert.False((await page.GetAsync("invitations")).Body.GetProperty("mail").GetBoolean());
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await page.SendAsync(HttpMethod.Post, "invitations", new { email = Dave })));
        Assert.Equal(0L, await scene.CountAsync("invitations"));
    }

    private static async Task<string> InviteAsync(Scene scene)
    {
        (int exitCode, string output, string error) = await scene.Server.CommandAsync("invitation", "create");
        Assert.Equal((0, string.Empty), (exitCode, error));
        Assert.Contains($"{RunningServer.Origin}/#invite=", output, StringComparison.Ordinal);
        return output.Split('\n')[0].Split(": ")[1].Trim();
    }

    private static Task<Accounts.Answer> CheckAsync(Scene scene, string code) =>
        scene.Server.SendAsync(HttpMethod.Post, "/api/v1/invitations/check", new { code });

    private static Task<Accounts.Answer> RegisterAsync(Scene scene, string code, string login, string? name = null, string device = "Phone", string? token = null) =>
        scene.Server.SendAsync(HttpMethod.Post, "/api/v1/accounts", new { code, loginName = login, displayName = name, deviceName = device, token });

    private static async Task<string> DoAsync(Scene scene, params string[] command)
    {
        (int exitCode, string output, string error) = await scene.Server.CommandAsync(command);
        Assert.Equal((0, string.Empty), (exitCode, error));
        return output.Trim();
    }

    private static (HttpStatusCode, string?) Short(Accounts.Answer answer) => (answer.Status, answer.Type);

    private static (HttpStatusCode, string?) Short(AdminPage.Answer answer) => (answer.Status, answer.Type);

    private async Task<Scene> SceneAsync(Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            RunningServer.WithoutBackgroundWork(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "1000")]);
            configure?.Invoke(builder);
        });
}
