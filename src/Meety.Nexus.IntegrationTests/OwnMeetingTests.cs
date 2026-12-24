using System.Net;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Meetings that users create without a call.</summary>
public sealed class OwnMeetingTests(PostgresServer postgres)
{
    [Fact]
    public async Task User_GetsAnOrdinaryMeeting_AndNexusKeepsNothing()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure);
        long revision = await scene.Alice.RevisionAsync();
        Accounts.Answer created = await scene.Alice.PostAsync("/api/v1/meetings");
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.StartsWith($"{FakeMeety.PublicUrl}/join#{FakeMeety.Admission}-", created.Body.GetProperty("url").GetString(), StringComparison.Ordinal);
        Assert.Single(created.Body.EnumerateObject());

        // An open meeting with Meety's defaults: whoever opens the link decides about their own camera on Meety's page.
        Assert.Equal($"POST /integration/v1/meetings Bearer {FakeMeety.Key} []", Assert.Single(meety.Requests));

        Assert.Equal((revision, 0L), (await scene.Alice.RevisionAsync(), await scene.CountAsync("calls")));
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.CallAsync(scene.Alice)).Status); // Not busy.
        Assert.Equal("connecting", await scene.Alice.StateAsync());
    }

    [Fact]
    public async Task Refusals_AreToldApart()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure, ["--Nexus:Meetings:PerHour=3"]);
        meety.Answer = FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 1);
        await ExpectAsync(scene.Alice, HttpStatusCode.ServiceUnavailable, Problems.NoFreeMeeting);
        Assert.Equal(3, meety.Requests.Count); // Asked again twice.
        meety.Answer = FakeMeety.Problem(401, null);
        await ExpectAsync(scene.Alice, HttpStatusCode.ServiceUnavailable, Problems.Unavailable);
        meety.Answer = FakeMeety.Created("https://elsewhere.test/join#abc");
        await ExpectAsync(scene.Alice, HttpStatusCode.ServiceUnavailable, Problems.Unavailable);
        Assert.Equal(5, meety.Requests.Count);

        meety.Answer = null;
        await ExpectAsync(scene.Alice, HttpStatusCode.TooManyRequests, Problems.TooManyRequests);
        Assert.Equal(HttpStatusCode.Created, (await scene.Bob.PostAsync("/api/v1/meetings")).Status);
    }

    [Fact]
    public async Task SwitchedOff_OnlyCallsHaveMeetings()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure, ["--Nexus:Meetings:OnRequest=false"]);
        await ExpectAsync(scene.Alice, HttpStatusCode.Forbidden, Problems.SwitchedOff);
        Assert.Empty(meety.Requests);
        Assert.False((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("meetings").GetBoolean());
    }

    /// <summary>A planned meeting is a link from Meety for its times; the mail names them as the user gave them.</summary>
    [Fact]
    public async Task PlannedMeeting_IsMailedToTheUser_WithACalendarFile()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using FakeMailServer mail = new();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), Both(meety, mail));
        await ConfirmAsync(scene.Alice, mail, Alice);
        DateTimeOffset start = new(2027, 1, 14, 9, 30, 0, TimeSpan.FromHours(1));

        Accounts.Answer created = await scene.Alice.PostAsync("/api/v1/meetings", new { startsAt = start, endsAt = start.AddHours(1), mailMe = true });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        string link = created.Body.GetProperty("url").GetString()!;
        Assert.Equal((start, Alice), (created.Body.GetProperty("startsAt").GetDateTimeOffset(), created.Body.GetProperty("mailedTo")[0].GetString()));
        string request = Assert.Single(meety.Requests);
        Assert.StartsWith("POST /integration/v1/scheduled-meetings ", request, StringComparison.Ordinal);
        Assert.Contains("\"startsAt\":\"2027-01-14T09:30:00+01:00\",\"endsAt\":\"2027-01-14T10:30:00+01:00\"", request, StringComparison.Ordinal);

        MimeMessage sent = Parse(await mail.MailAsync(Alice, 2));
        Assert.Equal("Alice Ahl invites you to a meeting", sent.Subject);
        Assert.Contains("Thursday 14 January 2027, 09:30 to 10:30 (UTC+01:00)", sent.TextBody, StringComparison.Ordinal);
        Assert.Contains(link, sent.TextBody, StringComparison.Ordinal);
        TextPart calendar = Assert.IsType<TextPart>(Assert.Single(sent.Attachments));
        Assert.Equal(("text/calendar", "PUBLISH", "meeting.ics"), (calendar.ContentType.MimeType, calendar.ContentType.Parameters["method"], calendar.FileName));
        Assert.Contains("DTSTART:20270114T083000Z\nDTEND:20270114T093000Z\n", calendar.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Meeting with Alice Ahl\n", calendar.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal(0L, await scene.CountAsync("calls"));
    }

    [Fact]
    public async Task WrongTimes_AndMeetyThatPlansNothing_AreTold()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Equal(Problems.InvalidMeeting, (await scene.Alice.PostAsync("/api/v1/meetings", new { startsAt = start })).Type);
        Assert.Empty(meety.Requests);

        meety.Answer = FakeMeety.Problem(400, "urn:meety:invalid-schedule");
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidMeeting), Short(await scene.Alice.PostAsync("/api/v1/meetings", new { startsAt = start, endsAt = start.AddDays(1) })));
        meety.Answer = FakeMeety.Problem(404, null);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await scene.Alice.PostAsync("/api/v1/meetings", new { startsAt = start, endsAt = start.AddHours(1) })));

        // Mail needs a mail server, and the own address.
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await scene.Alice.PostAsync("/api/v1/meetings", new { mailMe = true })));
        await using FakeMailServer mail = new();
        await using Scene mailing = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), Both(meety, mail));
        meety.Answer = null;
        Assert.Equal((HttpStatusCode.Conflict, Problems.EmailRequired), Short(await mailing.Alice.PostAsync("/api/v1/meetings", new { mailMe = true })));
    }

    /// <summary>Others get the link only where the operator allows it, and not too often.</summary>
    [Fact]
    public async Task Invitations_ToOthers_OnlyWhenSwitchedOn_AndLimited()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using FakeMailServer mail = new();
        await using (Scene off = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), Both(meety, mail)))
        {
            Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await off.Alice.PostAsync("/api/v1/meetings", new { invite = (string[])["guest@example.test"] })));
            Assert.False((await off.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("invitations").GetBoolean());
            Assert.Empty(meety.Requests);
        }

        await using Scene scene = await Scene.CreateAsync(
            await postgres.CreateDatabaseAsync(), Both(meety, mail), ["--Nexus:Meetings:InviteOthers=true", "--Nexus:Meetings:InvitationsPerDay=3"]);
        Assert.True((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("invitations").GetBoolean());
        Accounts.Answer created = await scene.Alice.PostAsync("/api/v1/meetings", new { invite = (string[])["guest@example.test", " GUEST@example.test", "other@example.test"] });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal(["guest@example.test", "other@example.test"], created.Body.GetProperty("mailedTo").EnumerateArray().Select(to => to.GetString()));
        Assert.Contains("Alice Ahl invites you to a meeting that has begun", Parse(await mail.MailAsync("other@example.test")).TextBody, StringComparison.Ordinal);
        Assert.Empty(Parse(await mail.MailAsync("guest@example.test")).Attachments);

        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), Short(await scene.Alice.PostAsync("/api/v1/meetings", new { invite = (string[])["a@example.test", "b@example.test"] })));
        Assert.Equal(HttpStatusCode.Created, (await scene.Bob.PostAsync("/api/v1/meetings", new { invite = (string[])["a@example.test"] })).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidEmail), Short(await scene.Bob.PostAsync("/api/v1/meetings", new { invite = (string[])["nobody"] })));
        string[] eleven = [.. Enumerable.Range(0, 11).Select(index => $"g{index}@example.test")];
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidMeeting), Short(await scene.Bob.PostAsync("/api/v1/meetings", new { invite = eleven })));
        // More than a day allows, at once: a mistake, not a reason to wait.
        string[] four = ["c@example.test", "d@example.test", "e@example.test", "f@example.test"];
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidMeeting), Short(await scene.Carol.PostAsync("/api/v1/meetings", new { invite = four })));
        Assert.Equal(2, meety.Requests.Count);

        // A full queue refuses before Meety is asked, and what was refused costs nothing.
        Mailer mailer = scene.Server.Services.GetRequiredService<Mailer>();
        mailer.MaxWaiting = 0;
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), Short(await scene.Carol.PostAsync("/api/v1/meetings", new { invite = four[..3] })));
        Assert.Equal(2, meety.Requests.Count);
        mailer.MaxWaiting = 500;
        Assert.Equal(HttpStatusCode.Created, (await scene.Carol.PostAsync("/api/v1/meetings", new { invite = four[..3] })).Status);
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), Short(await scene.Carol.PostAsync("/api/v1/meetings", new { invite = four[3..] })));
    }

    private const string Alice = "alice@example.test";

    private static Action<WebApplicationBuilder> Both(FakeMeety meety, FakeMailServer mail) => builder =>
    {
        meety.Configure(builder);
        mail.Configure(builder);
    };

    private static async Task ConfirmAsync(Device device, FakeMailServer mail, string address)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await device.PostAsync("/api/v1/account/email", new { address })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await device.PostAsync("/api/v1/account/email/confirmation", new { code = await mail.CodeAsync(address) })).Status);
    }

    private static MimeMessage Parse(string text) => MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    private static (HttpStatusCode, string?) Short(Accounts.Answer answer) => (answer.Status, answer.Type);

    private static async Task ExpectAsync(Device device, HttpStatusCode status, string type)
    {
        Accounts.Answer answer = await device.PostAsync("/api/v1/meetings");
        Assert.Equal((status, type), (answer.Status, answer.Type));
    }
}
