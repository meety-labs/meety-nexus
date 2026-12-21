using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Invitations to make an account.</summary>
public static class InvitationEndpoints
{
    /// <param name="Invitations">The newest first, at most 200. Used, withdrawn and expired ones stay 30 days.</param>
    /// <param name="DefaultHours">How long a new invitation is valid if no end is given.</param>
    /// <param name="LongestHours">The latest end that can be given, from now.</param>
    /// <param name="Mail">Invitations can be sent by mail.</param>
    public sealed record InvitationsAnswer(IReadOnlyList<InvitationInfo> Invitations, int DefaultHours, int LongestHours, bool Mail);

    /// <param name="ExpiresAt">Between 15 minutes and 30 days from now. Missing: the default validity.</param>
    /// <param name="Email">Sends the invitation there, with the link and a QR code. The new account gets this address. An open
    /// invitation to the same address stops working.</param>
    /// <param name="Note">Whom it is for, 1 to 64 characters. Only administrators see it.</param>
    public sealed record CreateInvitationRequest(DateTimeOffset? ExpiresAt = null, string? Email = null, string? Note = null);

    /// <param name="Invitation">As it is listed.</param>
    /// <param name="Code">Shown only in this answer.</param>
    /// <param name="Url">Opens the communication client with a form to make an account. Browsers do not send the part after #
    /// to servers.</param>
    /// <param name="QrCode">The link as a QR code: a PNG picture as a <c>data:</c> URL.</param>
    public sealed record NewInvitationAnswer(InvitationInfo Invitation, string Code, string Url, string QrCode);

    internal static void MapInvitationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/invitations", ListAsync).WithName("Invitations").WithSummary("Invitations to make an account, the newest first")
            .Produces<InvitationsAnswer>();
        api.MapPost("/invitations", CreateAsync).WithName("CreateInvitation").WithSummary("Create an invitation, and perhaps send it")
            .WithDescription("With an address, the mail goes out after the answer; the status shows delivery problems. Needs a confirmation.")
            .Produces<NewInvitationAnswer>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapDelete("/invitations/{id:guid}", WithdrawAsync).WithName("WithdrawInvitation").WithSummary("Withdraw an invitation")
            .WithDescription("Its link stops working. Repeating it changes nothing.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<Ok<InvitationsAnswer>> ListAsync(Invitations invitations, IOptions<AccountOptions> options, CancellationToken cancellationToken) =>
        TypedResults.Ok(new InvitationsAnswer(
            await invitations.ListAsync(cancellationToken).ConfigureAwait(false), options.Value.InvitationHours, (int)Invitations.Longest.TotalHours, invitations.MailIsOn));

    private static async Task<IResult> CreateAsync(
        CreateInvitationRequest request, Invitations invitations, IOptions<AccountOptions> options, PublicAddress address, TimeProvider time,
        HttpContext context, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset expiresAt = request.ExpiresAt?.ToUniversalTime() ?? now.AddHours(options.Value.InvitationHours);
        if (expiresAt < now + Invitations.Shortest || expiresAt > now + Invitations.Longest)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidExpiry, "An invitation ends between 15 minutes and 30 days from now.");
        }

        string? email = null;
        if (!string.IsNullOrWhiteSpace(request.Email) && (email = EmailAddresses.Clean(request.Email)) is null)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidEmail, "Enter an e-mail address like name@example.com.");
        }

        string? note = null;
        if (!string.IsNullOrWhiteSpace(request.Note) && (note = Names.Clean(request.Note)) is null)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, "A note has 1 to 64 visible characters.");
        }

        (InvitationOutcome outcome, NewInvitation? created) = await invitations
            .CreateAsync(context.Actor(), expiresAt, email, note, cancellationToken).ConfigureAwait(false);
        if (created is null)
        {
            return Refused(outcome);
        }

        string url = address.InvitationLink(created.Code);
        return TypedResults.Json(new NewInvitationAnswer(created.Invitation, created.Code, url, QrCodes.DataUrl(url)), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> WithdrawAsync(Guid id, Invitations invitations, HttpContext context, CancellationToken cancellationToken)
    {
        InvitationOutcome outcome = await invitations.WithdrawAsync(context.Actor(), id, cancellationToken).ConfigureAwait(false);
        return outcome is InvitationOutcome.Done ? TypedResults.NoContent() : Refused(outcome);
    }

    private static ProblemHttpResult Refused(InvitationOutcome outcome) => outcome switch
    {
        InvitationOutcome.UnknownInvitation => Problems.Create(StatusCodes.Status404NotFound, Problems.InvitationNotFound, "There is no such invitation."),
        InvitationOutcome.AlreadyUsed => Problems.Create(StatusCodes.Status409Conflict, Problems.InvitationUsed, "This invitation has been used. The account stays."),
        InvitationOutcome.EmailTaken => Problems.Create(StatusCodes.Status409Conflict, Problems.EmailTaken, "A user has this address already."),
        InvitationOutcome.MailOff => Problems.Create(StatusCodes.Status403Forbidden, Problems.SwitchedOff, "No mail server is set. Pass on the link instead."),
        InvitationOutcome.MailBusy => Problems.Create(StatusCodes.Status429TooManyRequests, Problems.TooManyRequests, "Too many mails are waiting. Try again later."),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };
}
