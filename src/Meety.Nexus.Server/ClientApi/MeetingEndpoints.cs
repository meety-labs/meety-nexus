using System.Text.Json.Serialization;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Meetings without a call, now or at a planned time. Nexus gets the link from Meety, hands it on, mails it
/// if asked, and keeps nothing.</summary>
public static class MeetingEndpoints
{
    /// <summary>All fields can be left out: a meeting now, mailed to nobody.</summary>
    /// <param name="StartsAt">Planned start, with the offset in which the mails show the times. Only with <paramref name="EndsAt"/>.</param>
    /// <param name="EndsAt">Planned end: at most 12 hours after the start, and at most 90 days from now.</param>
    /// <param name="MailMe">Mail the link to the own confirmed address.</param>
    /// <param name="Invite">Mail the link to these addresses: if the server allows it (`features.invitations`), at most 10 with the own one.</param>
    public sealed record MeetingRequest(DateTimeOffset? StartsAt = null, DateTimeOffset? EndsAt = null, bool MailMe = false, string[]? Invite = null);

    /// <param name="Url">Whoever has it can enter. It is shown only in this answer and in the mails.</param>
    /// <param name="StartsAt">Of a planned meeting.</param>
    /// <param name="EndsAt">Of a planned meeting.</param>
    /// <param name="MailedTo">The addresses that a mail goes to.</param>
    public sealed record MeetingAnswer(
        string Url,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? StartsAt = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndsAt = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? MailedTo = null);

    /// <summary>The user waits for it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    internal static void MapMeetingEndpoints(this RouteGroupBuilder api) =>
        api.MapPost("/meetings", CreateAsync).RequireRateLimiting(ClientLimits.Meetings)
            .WithName("CreateMeeting").WithSummary("Create a meeting without a call, now or for later")
            .WithDescription("An ordinary meeting of Meety: whoever has the link can enter. Nexus keeps nothing of it and it does not make the user busy. "
                + "Without times it begins now and ends by itself when nobody is in it. With `startsAt` and `endsAt` the link opens 15 minutes "
                + "before the start and starts the meeting until the end; it cannot be withdrawn. The link can be mailed, with a calendar file "
                + "for a planned meeting.")
            .Produces<MeetingAnswer>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> CreateAsync(
        MeetingRequest? request, MeetyClient meety, EmailService emails, EmailMessages messages, Mailer mailer, InvitationLimits limits,
        IOptions<MeetingOptions> options, TimeProvider time, HttpContext context, IHostApplicationLifetime lifetime)
    {
        if (!options.Value.OnRequest)
        {
            return OwnAccountEndpoints.Off("Meetings without a call are switched off.");
        }

        request ??= new MeetingRequest();
        if ((request.StartsAt is null) != (request.EndsAt is null))
        {
            return Invalid("Give the start and the end, or neither.");
        }

        List<string> others = [];
        foreach (string? text in request.Invite ?? [])
        {
            if (EmailAddresses.Clean(text) is not { } address)
            {
                return OwnAccountEndpoints.InvalidEmail();
            }

            if (!others.Exists(known => EmailAddresses.Key(known) == EmailAddresses.Key(address)))
            {
                others.Add(address);
            }
        }

        bool mailing = request.MailMe || others.Count > 0;
        if (mailing && !mailer.IsOn)
        {
            return OwnAccountEndpoints.Off("This server sends no mail.");
        }

        if (others.Count > 0 && !options.Value.InviteOthers)
        {
            return OwnAccountEndpoints.Off("This server does not send invitations to others.");
        }

        SignedInDevice me = context.Device();
        List<string> recipients = [];
        if (request.MailMe)
        {
            if ((await emails.GetAsync(me, context.RequestAborted).ConfigureAwait(false)).Email is not { } own)
            {
                return Problems.Create(StatusCodes.Status409Conflict, Problems.EmailRequired, "Confirm your e-mail address first.");
            }

            recipients.Add(own);
            others.RemoveAll(other => EmailAddresses.Key(other) == EmailAddresses.Key(own));
        }

        recipients.AddRange(others);
        if (recipients.Count > InvitationLimits.PerMeeting)
        {
            return Invalid($"At most {InvitationLimits.PerMeeting} addresses.");
        }

        if (others.Count > limits.PerDay)
        {
            return Invalid($"At most {limits.PerDay} addresses of others a day.");
        }

        // Kept only when the mails are queued: a request that fails below costs nothing.
        using InvitationLimits.Reservation? allowance = others.Count > 0 ? limits.Reserve(me.User.Id, others.Count) : null;
        if (others.Count > 0 && allowance is null)
        {
            return RequestLimits.TooMany(context, TimeSpan.FromHours(1));
        }

        // Before Meety is asked: with a full queue nothing is sent, and the user hears it.
        List<MailPlace> places = [];
        try
        {
            foreach (string _ in recipients)
            {
                if (mailer.Hold() is not { } place)
                {
                    return RequestLimits.TooMany(context, TimeSpan.FromMinutes(1));
                }

                places.Add(place);
            }

            string link;
            if (request.StartsAt is { } startsAt && request.EndsAt is { } endsAt)
            {
                PlanningAnswer planned = await meety.ScheduleAsync(startsAt, endsAt, lifetime.ApplicationStopping).ConfigureAwait(false);
                switch (planned.Failure)
                {
                    case PlanningFailure.Off:
                        return OwnAccountEndpoints.Off("Meety plans no meetings on this server.");
                    case PlanningFailure.InvalidTimes:
                        return Invalid("The end must be after the start, at most 12 hours later, and at most 90 days from now.");
                    case PlanningFailure.Unavailable:
                        return Unavailable();
                }

                link = planned.Link!;
            }
            else
            {
                // Not the end of the request: Meety would create the meeting all the same.
                Meetings.MeetingAnswer answer = await meety.CreateOpenAsync(time.GetUtcNow() + Patience, lifetime.ApplicationStopping).ConfigureAwait(false);
                if (answer.Link is not { } created)
                {
                    return answer.Failure is CallFailure.NoFreeMeeting
                        ? Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.NoFreeMeeting, "No meeting is free at the moment. Try again later.")
                        : Unavailable();
                }

                link = created;
            }

            for (int index = 0; index < recipients.Count; index++)
            {
                places[index].Send(messages.Invitation(recipients[index], me.User.DisplayName, link, request.StartsAt, request.EndsAt));
            }

            allowance?.Keep();

            return TypedResults.Json(
                new MeetingAnswer(link, request.StartsAt, request.EndsAt, mailing ? [.. recipients] : null), statusCode: StatusCodes.Status201Created);
        }
        finally
        {
            places.ForEach(place => place.Dispose());
        }
    }

    private static ProblemHttpResult Invalid(string title) => Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidMeeting, title);

    private static ProblemHttpResult Unavailable() =>
        Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.Unavailable, "Not available at the moment. Try again.");
}
