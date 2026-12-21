using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

namespace Meety.Nexus.IntegrationTests;

/// <summary>One installation is used in every way that has to do with secrets, also wrongly. Afterwards none
/// of them may be found where others could read it.</summary>
[Collection("Alone")]
public sealed class LeakTests(PostgresServer postgres)
{
    private const string NewPassword = "another long password";
    private const string WrongPassword = "a wrong long password";
    private const string WrongCode = "ZZZZ-ZZZZ-ZZZZ";
    private const string Address = "wonderland@private-address.test";
    private const string Administrator = "olga-operator";

    [Fact]
    public async Task Secrets_AreInNoLogTraceTableOrAnswerOfTheAdministration()
    {
        ConcurrentQueue<string> logs = [];
        List<Activity> spans = [];
        List<string> administration = [];
        Dictionary<string, string> secrets = new()
        {
            ["Meety's key"] = FakeMeety.Key,
            ["the link"] = "conference/meeting-",
            ["the question about the meeting"] = "meetings/meeting-",
            ["the password"] = AdminPage.Password,
            ["the new password"] = NewPassword,
            ["a wrong password"] = WrongPassword,
            ["a wrong code"] = WrongCode,
        };
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using FakeMailServer mail = new();
        string connection = await postgres.CreateDatabaseAsync();
        string tables;
        await using (Scene scene = await Scene.CreateAsync(connection, builder =>
        {
            meety.Configure(builder);
            mail.Configure(builder);
            builder.Logging.AddProvider(new LogCollector(logs));
            builder.Services.AddSingleton(new WatchTimes { Between = TimeSpan.FromMilliseconds(100) });
            builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.AddInMemoryExporter(spans));
        }, ["--OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:9", "--OTEL_EXPORTER_OTLP_TIMEOUT=200"]))
        {
            RunningServer server = scene.Server;
            secrets["the token of a program"] = scene.Alice.Token;

            // An administrator: setup, wrong and right sign-in, confirmation, another password.
            string setup = secrets["the setup code"] = await AdminPage.NewLinkAsync(server, "create", Administrator);
            AdminPage page = new(server);
            Assert.Equal(HttpStatusCode.BadRequest, (await page.SetupAsync(WrongCode)).Status);
            Assert.Equal(HttpStatusCode.Created, (await page.SetupAsync(setup)).Status);
            secrets["the first session"] = page.Cookie!.Split('=')[1];
            Assert.Equal(HttpStatusCode.BadRequest, (await page.SignInAsync(Administrator, WrongPassword)).Status);
            Assert.Equal(HttpStatusCode.Created, (await page.SignInAsync(Administrator, AdminPage.Password)).Status);
            secrets["the second session"] = page.Cookie.Split('=')[1];
            Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Post, "session/confirmation", new { password = AdminPage.Password })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Put, "me/password", new { password = NewPassword })).Status);

            // A code from the administrator for a browser, one that is not used, and one of the own user.
            string usersCode = secrets["the code of a user"] = await CodeAsync(page, scene.Bob.User);
            Accounts.Answer browser = await server.EnrolAsync(usersCode, "Kitchen tablet", RunningServer.Origin);
            Assert.Equal(HttpStatusCode.Created, browser.Status);
            string cookie = browser.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            secrets["the token of a browser"] = cookie.Split('=')[1];
            secrets["an unused code"] = await CodeAsync(page, scene.Carol.User);
            secrets["an own code"] = (await scene.Alice.PostAsync("/api/v1/devices/codes")).Body.GetProperty("code").GetString()!;
            Assert.Equal(HttpStatusCode.BadRequest, (await server.EnrolAsync(WrongCode)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await server.EnrolAsync(secrets["an unused code"], origin: "https://elsewhere.test")).Status);

            // An address, a code to sign in, a token that the program chose, and a meeting without a call.
            await scene.Alice.PostAsync("/api/v1/account/email", new { address = Address });
            secrets["the code for an address"] = await mail.CodeAsync(Address);
            Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PostAsync("/api/v1/account/email/confirmation", new { code = secrets["the code for an address"] })).Status);
            await server.SendAsync(HttpMethod.Post, "/api/v1/sign-in/email", new { address = Address });
            secrets["the code to sign in"] = await mail.CodeAsync(Address, 2);
            string chosen = secrets["the token of the program's choice"] = Server.Accounts.Secrets.NewToken();
            Assert.Equal(HttpStatusCode.Created, (await server.EnrolAsync(secrets["the code to sign in"], chosen: chosen)).Status);
            await server.SendAsync(HttpMethod.Post, "/api/v1/sign-in/email", new { address = Address });
            secrets["an unused code to sign in"] = await mail.CodeAsync(Address, 3);
            Assert.Equal(HttpStatusCode.Created, (await scene.Alice.PostAsync("/api/v1/meetings")).Status);

            // An invitation by mail that is checked and used, and one that is not.
            string invitation = secrets["the code of an invitation"] =
                (await page.SendAsync(HttpMethod.Post, "invitations", new { email = "dave@example.test" })).Body.GetProperty("code").GetString()!;
            Assert.Equal(invitation, await mail.CodeAsync("dave@example.test"));
            Assert.Equal(HttpStatusCode.OK, (await server.SendAsync(HttpMethod.Post, "/api/v1/invitations/check", new { code = invitation })).Status);
            Accounts.Answer invited = await server.SendAsync(HttpMethod.Post, "/api/v1/accounts", new { code = invitation, loginName = "dave", deviceName = "Phone" });
            Assert.Equal(HttpStatusCode.Created, invited.Status);
            secrets["the token of an invited person"] = invited.Body.GetProperty("token").GetString()!;
            secrets["an unused invitation"] = (await page.SendAsync(HttpMethod.Post, "invitations", new { note = "Erin" })).Body.GetProperty("code").GetString()!;

            // Searching, and a login name that is taken.
            Assert.Equal(HttpStatusCode.OK, (await scene.Alice.GetAsync("/api/v1/users?search=Carol%20Da")).Status);
            Assert.Equal(HttpStatusCode.Conflict, (await page.SendAsync(HttpMethod.Post, "users", new { loginName = "carol" })).Status);

            // A call, with somebody who wants its link without being in it.
            Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
            await scene.Bob.ActAsync(call, "accept");
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
            while (await scene.Alice.StateAsync(call) != "ready")
            {
                await Task.Delay(20, limit.Token);
            }

            Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(call, "join")).Status);
            meety.AnswerQuestion = FakeMeety.Problem(404, "urn:meety:conference-not-found");
            await server.UntilAsync(() => logs.Any(line => line.Contains("whether a meeting is still running", StringComparison.Ordinal)));
            Assert.Equal(HttpStatusCode.NotFound, (await scene.Carol.ActAsync(call, "join")).Status);

            // What administrators see, while the call has a link.
            foreach (string path in (string[])["status", "audit", "users", $"users/{scene.Bob.User}", $"users/{scene.Bob.User}/devices", "recovery/cleanup", "session"])
            {
                AdminPage.Answer answer = await page.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, answer.Status);
                administration.Add(answer.Body.GetRawText());
            }

            tables = await EverythingStoredAsync(connection);
            await scene.Alice.ActAsync(call, "hang-up");
        }

        string output = string.Join('\n', logs.Where(line => !line.StartsWith("Debug", StringComparison.Ordinal) && !line.StartsWith("Trace", StringComparison.Ordinal)));
        string traces = string.Join('\n', spans.Select(span => $"{span.DisplayName} {span.StatusDescription} "
            + string.Join(' ', span.TagObjects.Concat(span.Events.SelectMany(item => item.Tags)).Select(tag => $"{tag.Key}={tag.Value}"))));

        // Everything that was refused here is ordinary.
        Assert.DoesNotContain(logs, line => line.StartsWith("Error", StringComparison.Ordinal) || line.StartsWith("Critical", StringComparison.Ordinal));

        // The search looks at something.
        Assert.Contains("Audit: SignIn", output, StringComparison.Ordinal);
        Assert.Contains("/join", traces, StringComparison.Ordinal);
        Assert.Contains("Kitchen tablet", string.Concat(administration), StringComparison.Ordinal);
        Assert.Contains("Kitchen tablet", tables, StringComparison.Ordinal);

        foreach ((string what, string secret) in secrets)
        {
            foreach (string form in (string[])[secret, secret.Replace("-", string.Empty, StringComparison.Ordinal)])
            {
                Absent(what, form, output, "a log");
                Absent(what, form, traces, "a trace");
                Absent(what, form, string.Concat(administration), "an answer of the administration");
                Absent(what, form, tables, "a table");
            }
        }

        // Administrators and the database know names. Logs and traces do not.
        foreach (string name in (string[])["Carol", "carol", "Alice", "alice", "Bob Berg", "Kitchen tablet", Administrator, Address.Split('@')[1]])
        {
            Absent($"The name {name}", name, output, "a log");
            Absent($"The name {name}", name, traces, "a trace");
        }
    }

    private static void Absent(string what, string text, string where, string place) =>
        Assert.False(where.Contains(text, StringComparison.Ordinal), $"{what} is in {place}.");

    private static async Task<string> CodeAsync(AdminPage page, Guid user) =>
        (await page.SendAsync(HttpMethod.Post, $"users/{user}/code")).Body.GetProperty("code").GetString()!;

    /// <summary>All rows of all tables as text.</summary>
    private static async Task<string> EverythingStoredAsync(string connection)
    {
        string names = await PostgresServer.ReadAsync<string>(
            connection, "SELECT json_agg(format('%I.%I', schemaname, tablename))::text FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')");
        List<string> rows = [];
        foreach (string table in JsonSerializer.Deserialize<string[]>(names)!)
        {
            rows.Add(await PostgresServer.ReadAsync<string>(connection, $"SELECT coalesce(json_agg(row)::text, '') FROM {table} AS row"));
        }

        return string.Join('\n', rows);
    }
}
