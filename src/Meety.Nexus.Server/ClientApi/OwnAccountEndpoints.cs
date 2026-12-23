using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Notifications;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>What users decide about their own account: address, picture, and whether others see them connected.</summary>
public static class OwnAccountEndpoints
{
    /// <summary>What this server offers. A client hides the rest.</summary>
    /// <param name="Email">Users can give an e-mail address.</param>
    /// <param name="Gravatar">The picture can be taken over from gravatar.com.</param>
    /// <param name="Presence">People who saved each other see whether the other one is connected.</param>
    /// <param name="Meetings">Users can create meetings without a call, now or for later.</param>
    /// <param name="Invitations">Users can mail the link of a meeting to others, not only to themselves.</param>
    /// <param name="Messages">Users have conversations with messages. Missing from servers before they existed.</param>
    /// <param name="Attachments">What users may send as files in messages; `null` if they cannot.</param>
    public sealed record FeaturesAnswer(
        bool Email, bool Gravatar, bool Presence, bool Meetings, bool Invitations, bool Messages, AttachmentsAnswer? Attachments);

    /// <param name="MaxFileBytes">The largest file.</param>
    /// <param name="MaxPerMessage">Files in one message.</param>
    /// <param name="QuotaBytes">All files of a user together, sent or not.</param>
    public sealed record AttachmentsAnswer(long MaxFileBytes, int MaxPerMessage, long QuotaBytes);

    /// <param name="User">As others see the own user, with the present name and picture.</param>
    /// <param name="Email">The confirmed e-mail address; <c>null</c> if there is none. Nobody else sees it.</param>
    /// <param name="EmailToConfirm">The address that a code was sent to; <c>null</c> if none is waiting.</param>
    /// <param name="ShowsPresence">Whether people who saved each other may see this user connected.</param>
    /// <param name="Features">What this server offers.</param>
    /// <param name="RemovesPhotoLocation">Whether the server removes the location from photos that the own user sends (JPEG, PNG and
    /// WebP; other files are sent as they are). New accounts get the default of the installation.</param>
    /// <param name="NotifiesMessages">Whether devices with notifications switched on are woken for new messages from others,
    /// not only for calls. On for new accounts.</param>
    public sealed record AccountAnswer(
        Person User, string? Email, string? EmailToConfirm, bool ShowsPresence, FeaturesAnswer Features, bool RemovesPhotoLocation, bool NotifiesMessages);

    /// <summary>Only what is named changes.</summary>
    /// <param name="ShowsPresence">Whether people who saved each other may see this user connected.</param>
    /// <param name="RemovesPhotoLocation">Whether the server removes the location from photos that the own user sends from now on.</param>
    /// <param name="NotifiesMessages">Whether devices with notifications switched on are woken for new messages from others.</param>
    public sealed record ChangeAccountRequest(bool? ShowsPresence = null, bool? RemovesPhotoLocation = null, bool? NotifiesMessages = null);

    /// <param name="Address">Where the code is sent.</param>
    public sealed record EmailRequest(string? Address);

    /// <param name="Code">From the mail.</param>
    public sealed record ConfirmEmailRequest(string? Code);

    /// <param name="Picture">The version of the picture, as in other answers.</param>
    public sealed record PictureAnswer(string Picture);

    /// <summary>More than the largest picture, so that a file that is too large gets an answer of its own.</summary>
    private const int MaxUploadBytes = 8 * 1024 * 1024;

    internal static void MapOwnAccountEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/account", GetAsync).WithName("Account").WithSummary("What the own user has decided about the account, and what this server offers");
        api.MapPatch("/account", ChangeAsync).WithName("ChangeAccount").WithSummary("Change some of it").Produces(StatusCodes.Status204NoContent);

        api.MapPost("/account/email", RequestEmailAsync).RequireRateLimiting(ClientLimits.Codes)
            .WithName("RequestEmail").WithSummary("Send a code to a new e-mail address")
            .WithDescription("The present address stays until the code is entered. An earlier code for another address stops working.")
            .Produces(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapPost("/account/email/confirmation", ConfirmEmailAsync).RequireRateLimiting(ClientLimits.Codes)
            .WithName("ConfirmEmail").WithSummary("Confirm the new e-mail address with the code")
            .WithDescription("The address from before gets a mail about it.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapDelete("/account/email/confirmation", WithdrawEmailAsync).WithName("WithdrawEmail").WithSummary("Withdraw a new e-mail address that waits for its code")
            .WithDescription("The present address stays.").Produces(StatusCodes.Status204NoContent);
        api.MapDelete("/account/email", RemoveEmailAsync).WithName("RemoveEmail").WithSummary("Remove the own e-mail address, and a new one that waits for its code")
            .Produces(StatusCodes.Status204NoContent);

        api.MapPut("/account/picture", SetPictureAsync).RequireRateLimiting(ClientLimits.Codes).DisableRequestLimit()
            .WithName("SetPicture").WithSummary("Set the own picture")
            .WithDescription($"The content is the file itself: PNG or JPEG, at most {PictureService.MaxBytes / 1024} KiB and {PictureFormat.MaxSide} x {PictureFormat.MaxSide} points. "
                + "Cut and encode it in the client, so that places and other details in a photo do not leave the device.")
            .Accepts<byte[]>(PictureFormat.Jpeg, PictureFormat.Png)
            .Produces<PictureAnswer>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapDelete("/account/picture", RemovePictureAsync).WithName("RemovePicture").WithSummary("Remove the own picture").Produces(StatusCodes.Status204NoContent);
        api.MapGet("/account/gravatar", GravatarAsync).RequireRateLimiting(ClientLimits.Codes)
            .WithName("Gravatar").WithSummary("The picture that gravatar.com has for the own e-mail address")
            .WithDescription("It changes nothing. Show it, and send it like any other picture. Ask only when the user wants it.")
            .Produces<byte[]>(StatusCodes.Status200OK, PictureFormat.Jpeg, PictureFormat.Png)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);

        api.MapGet("/users/{id:guid}/picture/{version}", PictureAsync).WithName("UserPicture").WithSummary("The picture of a user")
            .WithDescription("`version` is `picture` in the answer that named the user. The content for a version never changes, so it can be kept.")
            .Produces<byte[]>(StatusCodes.Status200OK, PictureFormat.Jpeg, PictureFormat.Png).ProducesProblem(StatusCodes.Status404NotFound);
        api.MapGet("/presence", PresenceAsync).WithName("Presence").WithSummary("Who is connected now")
            .WithDescription("Only people who saved the own user and were saved by them, and who do not hide. Nothing is said about the others. "
                + "Ask again after the events `sync` and `presence`.");
    }

    private static async Task<AccountAnswer> GetAsync(
        EmailService emails, PresenceService presence, GravatarClient gravatar, IOptions<MeetingOptions> meetings, Conversations conversations,
        Attachments attachments, NotificationService notifications, HttpContext context)
    {
        SignedInDevice me = context.Device();
        OwnEmail email = await emails.GetAsync(me, context.RequestAborted).ConfigureAwait(false);
        return new AccountAnswer(
            me.User, email.Email, email.Waiting, await presence.ShowsAsync(me, context.RequestAborted).ConfigureAwait(false),
            new FeaturesAnswer(emails.IsOn, emails.IsOn && gravatar.IsOn, presence.IsOn, meetings.Value.OnRequest,
                emails.IsOn && meetings.Value.OnRequest && meetings.Value.InviteOthers, conversations.IsOn,
                conversations.IsOn && attachments.IsOn
                    ? new AttachmentsAnswer(attachments.Limits.MaxFileBytes, attachments.Limits.MaxPerMessage, attachments.Limits.QuotaBytes)
                    : null),
            await attachments.RemovesPhotoLocationAsync(me, context.RequestAborted).ConfigureAwait(false),
            await notifications.NotifiesMessagesAsync(me, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> ChangeAsync(
        ChangeAccountRequest request, PresenceService presence, Attachments attachments, NotificationService notifications, HttpContext context)
    {
        if (request.ShowsPresence is { } show)
        {
            await presence.ShowAsync(context.Device(), show, context.RequestAborted).ConfigureAwait(false);
        }

        if (request.RemovesPhotoLocation is { } remove)
        {
            await attachments.SetRemovesPhotoLocationAsync(context.Device(), remove, context.RequestAborted).ConfigureAwait(false);
        }

        if (request.NotifiesMessages is { } notify)
        {
            await notifications.SetNotifiesMessagesAsync(context.Device(), notify, context.RequestAborted).ConfigureAwait(false);
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> RequestEmailAsync(EmailRequest request, EmailService emails, HttpContext context)
    {
        if (EmailAddresses.Clean(request.Address) is not { } address)
        {
            return InvalidEmail();
        }

        return await emails.RequestAsync(context.Device(), address, context.RequestAborted).ConfigureAwait(false) switch
        {
            EmailOutcome.Done => TypedResults.Accepted((string?)null),
            EmailOutcome.MailOff => Off("This server sends no mail."),
            _ => RequestLimits.TooMany(context, TimeSpan.FromMinutes(1)),
        };
    }

    private static async Task<IResult> ConfirmEmailAsync(ConfirmEmailRequest request, EmailService emails, HttpContext context) =>
        await emails.ConfirmAsync(context.Device(), request.Code, context.RequestAborted).ConfigureAwait(false) switch
        {
            EmailOutcome.Done => TypedResults.NoContent(),
            EmailOutcome.Taken => Problems.Create(StatusCodes.Status409Conflict, Problems.EmailTaken, "Another user has this address."),
            _ => Problems.Create(StatusCodes.Status400BadRequest, Problems.CodeNotValid, "The code is not valid. Ask for a new one."),
        };

    private static async Task<IResult> WithdrawEmailAsync(EmailService emails, HttpContext context)
    {
        await emails.WithdrawAsync(context.Device(), context.RequestAborted).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RemoveEmailAsync(EmailService emails, HttpContext context)
    {
        await emails.RemoveAsync(context.Device(), context.RequestAborted).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SetPictureAsync(PictureService pictures, HttpContext context) =>
        await ReadAsync(context.Request, context.RequestAborted).ConfigureAwait(false) is { } file
        && await pictures.SetAsync(context.Device(), file, context.RequestAborted).ConfigureAwait(false) is { } version
            ? TypedResults.Ok(new PictureAnswer(version))
            : Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidPicture,
                $"Send a PNG or JPEG picture with at most {PictureService.MaxBytes / 1024} KiB and {PictureFormat.MaxSide} x {PictureFormat.MaxSide} points.");

    private static async Task<IResult> RemovePictureAsync(PictureService pictures, HttpContext context)
    {
        await pictures.RemoveAsync(context.Device(), context.RequestAborted).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> GravatarAsync(GravatarClient gravatar, EmailService emails, HttpContext context)
    {
        if (!gravatar.IsOn)
        {
            return Off("This server does not use Gravatar.");
        }

        GravatarAnswer? answer = (await emails.GetAsync(context.Device(), context.RequestAborted).ConfigureAwait(false)).Email is { } email
            ? await gravatar.FindAsync(email, context.RequestAborted).ConfigureAwait(false)
            : null;
        return answer switch
        {
            { File: { } file } => TypedResults.Bytes(file.Content, file.Type),
            { Reached: false } => Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.Unavailable, "Not available at the moment. Try again."),
            _ => NoPicture(),
        };
    }

    private static async Task<IResult> PictureAsync(Guid id, string version, PictureService pictures, HttpContext context)
    {
        if (await pictures.FindAsync(id, version, context.RequestAborted).ConfigureAwait(false) is not { } file)
        {
            return NoPicture();
        }

        Pages.Keep(context);
        return TypedResults.Bytes(file.Content, file.Type);
    }

    /// <param name="Users">Their IDs, in no order.</param>
    public sealed record PresenceAnswer(IReadOnlyList<Guid> Users);

    private static async Task<PresenceAnswer> PresenceAsync(PresenceService presence, HttpContext context) =>
        new(await presence.ConnectedAsync(context.Device().User.Id, context.RequestAborted).ConfigureAwait(false));

    private static TBuilder DisableRequestLimit<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBytes));

    /// <returns><c>null</c> as soon as it is too large.</returns>
    private static async Task<byte[]?> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        byte[] file = new byte[PictureService.MaxBytes + 1];
        int length = await request.Body.ReadAtLeastAsync(file, file.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        return length is 0 or > PictureService.MaxBytes ? null : file[..length];
    }

    internal static ProblemHttpResult InvalidEmail() =>
        Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidEmail, "Enter an e-mail address like name@example.com.");

    internal static ProblemHttpResult Off(string title) => Problems.Create(StatusCodes.Status403Forbidden, Problems.SwitchedOff, title);

    private static ProblemHttpResult NoPicture() => Problems.Create(StatusCodes.Status404NotFound, Problems.PictureNotFound, "There is no such picture.");
}
