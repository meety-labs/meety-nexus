using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>The state of the installation, what was done, and what helps after an incident or a restore.</summary>
public static class OperationEndpoints
{
    /// <param name="Records">The newest first.</param>
    /// <param name="More">There are older ones. Ask again with the last ID as <c>before</c>.</param>
    public sealed record AuditAnswer(IReadOnlyList<AuditEntry> Records, bool More);


    /// <param name="Address">Who gets it.</param>
    public sealed record TestMailRequest(string? Address);

    /// <param name="Failure">Why the mail server has not taken it; <c>null</c> if it has.</param>
    public sealed record TestMailAnswer(MailFailure? Failure);

    internal static void MapOperationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/status", async (Dashboard dashboard) => TypedResults.Ok(await dashboard.LookAsync().ConfigureAwait(false)))
            .WithName("Status").WithSummary("How the installation is doing")
            .WithDescription("A part that is `null` could not be determined. Contains the names of people in present calls.");
        api.MapPost("/mail/test", TestMailAsync).WithName("TestMail").WithSummary("Send a test mail now")
            .WithDescription("The answer says whether the mail server has taken it. Whether it arrives shows the mailbox.")
            .Produces<TestMailAnswer>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapGet("/audit", AuditAsync).WithName("Audit").WithSummary("What was done, 50 records at a time")
            .WithDescription("`from` and `to` are times, `action` is one of those in the records, `user` is the ID of a user.").Produces<AuditAnswer>().ProducesProblem(StatusCodes.Status400BadRequest);
        api.MapPost("/recovery/revoke-all", async (Recovery recovery, HttpContext context) =>
                TypedResults.Ok(await recovery.RevokeAllAsync(context.Actor(), context.RequestAborted).ConfigureAwait(false)))
            .WithName("RevokeAll").WithSummary("Sign out all devices of all users and withdraw all codes")
            .WithDescription("Also ends all calls. Administrators stay signed in. If it was interrupted, start it again. Needs a confirmation.")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapGet("/recovery/cleanup", async (Recovery recovery, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await recovery.FindLeftoversAsync(context.Actor(), cancellationToken).ConfigureAwait(false)))
            .WithName("Leftovers").WithSummary("What a cleanup after a restore would remove");
        api.MapPost("/recovery/cleanup", async (Recovery recovery, HttpContext context) =>
                TypedResults.Ok(await recovery.CleanUpAsync(context.Actor(), context.RequestAborted).ConfigureAwait(false)))
            .WithName("CleanUp").WithSummary("Remove temporary data from before the last start")
            .WithDescription("Users, devices, directories, the history and audit records stay, and so does everything that somebody has used since the start. "
                + "The answer says what was really removed. Needs a confirmation.")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapPost("/keys", async (Recovery recovery, HttpContext context) =>
        {
            await recovery.RenewKeysAsync(context.Actor()).ConfigureAwait(false);
            return TypedResults.NoContent();
        }).At(Entrance.Local);
    }

    private static async Task<IResult> TestMailAsync(
        TestMailRequest request, Mailer mailer, EmailMessages messages, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!mailer.IsOn)
        {
            return Problems.Create(StatusCodes.Status403Forbidden, Problems.SwitchedOff, "No mail server is set.");
        }

        return EmailAddresses.Clean(request.Address) is { } address
            ? TypedResults.Ok(new TestMailAnswer(await mailer.TryNowAsync(messages.Test(address, time.GetUtcNow().AddMinutes(1)), cancellationToken).ConfigureAwait(false)))
            : Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidEmail, "Enter an e-mail address like name@example.com.");
    }

    private static async Task<IResult> AuditAsync(
        DateTimeOffset? from, DateTimeOffset? to, string? action, Guid? user, long? before, AuditTrail trail, CancellationToken cancellationToken)
    {
        AuditAction? only = null;
        if (!string.IsNullOrEmpty(action))
        {
            if (!Enum.TryParse(action, ignoreCase: true, out AuditAction known) || !Enum.IsDefined(known))
            {
                return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidSearch, "There is no such action.");
            }

            only = known;
        }

        (IReadOnlyList<AuditEntry> records, bool more) = await trail.ReadAsync(new AuditQuery(from, to, only, user, before), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AuditAnswer(records, more));
    }
}
