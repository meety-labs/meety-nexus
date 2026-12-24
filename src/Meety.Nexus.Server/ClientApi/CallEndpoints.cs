using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Starting calls and acting on them.</summary>
public static class CallEndpoints
{
    private const string Problem = "application/problem+json";

    /// <param name="RequestId">Chosen by the client; the same when it repeats the request.</param>
    /// <param name="UserId">Who is called.</param>
    /// <param name="Type">What the caller has in mind: audio or video.</param>
    /// <param name="EndCall">A forgotten call that shall end first, after asking the user.</param>
    public sealed record StartRequest(Guid? RequestId, Guid? UserId, CallType? Type, Guid? EndCall = null);

    /// <param name="Id">To call the person.</param>
    /// <param name="DisplayName">For people to read.</param>
    /// <param name="Picture">The version of the picture; <c>null</c> if there is none.</param>
    public sealed record OtherUser(Guid Id, string DisplayName, string? Picture);

    /// <param name="Id">Of the call, not of the meeting.</param>
    /// <param name="Version">Grows with every state. Data with a lower version is out of date.</param>
    /// <param name="Type">Audio or video.</param>
    /// <param name="Role">Of the own user.</param>
    /// <param name="State">See the rules of calls.</param>
    /// <param name="OtherUser">The other person.</param>
    /// <param name="SecondsLeft">Whole seconds until this state ends by itself; <c>null</c> once the call is
    /// over.</param>
    /// <param name="OnThisDevice">This device started or accepted the call. Only such a device can join.</param>
    /// <param name="Failure">Why the call has the state <c>failed</c>.</param>
    /// <param name="EndReason">Why the call has the state <c>ended</c>: what a client does with a conversation that goes on. <c>null</c> in every other state, and for calls from before version 0.4.0.</param>
    public sealed record CallAnswer(
        Guid Id, int Version, CallType Type, CallRole Role, CallState State, OtherUser OtherUser, int? SecondsLeft, bool OnThisDevice,
        CallFailure? Failure, CallEndReason? EndReason);

    /// <param name="Revision">Grows with every change to the calls or settings of this user, also when the history is cleared.</param>
    /// <param name="SettingsVersion">If it is not the version of the settings you know, fetch them.</param>
    /// <param name="Current">The call that is not over, if there is one.</param>
    public sealed record SituationAnswer(long Revision, long SettingsVersion, CallAnswer? Current);

    /// <param name="Revision">As in <see cref="SituationAnswer"/>.</param>
    /// <param name="SettingsVersion">As in <see cref="SituationAnswer"/>.</param>
    /// <param name="Current">As in <see cref="SituationAnswer"/>.</param>
    /// <param name="Call">The call the request was about, also if it is over.</param>
    public sealed record ActionAnswer(long Revision, long SettingsVersion, CallAnswer? Current, CallAnswer? Call);

    /// <param name="OnLeave">What Meety's page does when the person leaves: <c>close</c> (default; a window of the client's
    /// own), <c>return</c> to the web client (an installed web app), or <c>closeOrReturn</c> (a browser tab).</param>
    public sealed record JoinRequest(Departure? OnLeave = null);

    /// <param name="Url">The link to the meeting. Whoever has it can enter the meeting, so it is kept
    /// only in memory.</param>
    /// <param name="AlsoElsewhere">The user is in this call on another device already: the link enters with camera,
    /// microphone and sound off. Say so.</param>
    /// <param name="ExpiresInSeconds">How long the link can be used to enter from now. A client that keeps it asks for a new
    /// one before then; a meeting entered stays.</param>
    public sealed record JoinAnswer(string Url, bool AlsoElsewhere = false, int ExpiresInSeconds = 0);

    /// <param name="Url">A personal link for another browser, to show as text and QR code. Whoever has it can join as the
    /// user while it is valid; keep it only in memory, and hide it when it expires.</param>
    /// <param name="ExpiresInSeconds">The time to enter with it.</param>
    public sealed record ElsewhereAnswer(string Url, int ExpiresInSeconds);

    /// <summary>For clients that show the conversation themselves, with one of LiveKit's SDKs.</summary>
    /// <param name="ServerUrl">Where the SDK connects to.</param>
    /// <param name="AccessToken">Whoever has it can enter the meeting as this user, so it is kept only in memory.</param>
    /// <param name="ExpiresInSeconds">The time to enter. A connection that exists goes on after it.</param>
    public sealed record MediaCredentialsAnswer(string ServerUrl, string AccessToken, int ExpiresInSeconds);

    /// <summary>Something else was first. The problem says what is true now, like a success.</summary>
    /// <param name="Type">What was refused. It keeps its meaning; the texts may change.</param>
    /// <param name="Title">For developers.</param>
    /// <param name="Status">409.</param>
    /// <param name="Revision">As in <see cref="ActionAnswer"/>.</param>
    /// <param name="SettingsVersion">As in <see cref="ActionAnswer"/>.</param>
    /// <param name="Current">As in <see cref="ActionAnswer"/>.</param>
    /// <param name="Call">As in <see cref="ActionAnswer"/>.</param>
    public sealed record RefusedAnswer(string Type, string Title, int Status, long Revision, long SettingsVersion, CallAnswer? Current, CallAnswer? Call);

    /// <summary>It has no revision, because it says nothing about the current call.</summary>
    public sealed record OneCallAnswer(CallAnswer Call);

    /// <summary>A call that is over. It does not change any more.</summary>
    /// <param name="Id">Of the call.</param>
    /// <param name="Type">Audio or video.</param>
    /// <param name="Role">Of the own user.</param>
    /// <param name="State">How it ended.</param>
    /// <param name="Missed">The own user was called and did not get to answer.</param>
    /// <param name="New">Missed, and no device has said yet that the user has seen it.</param>
    /// <param name="StartedAt">When the caller called.</param>
    /// <param name="OtherUser">The other person, or <c>null</c> if this user has been removed.</param>
    /// <param name="CanCall">The other person can be called with <c>POST /calls</c>. Not so if removed or disabled.</param>
    /// <param name="Failure">Why the call has the state <c>failed</c>.</param>
    /// <param name="EndReason">Why the call has the state <c>ended</c>: what a client does with a conversation that goes on. <c>null</c> in every other state, and for calls from before version 0.4.0.</param>
    public sealed record PastCallAnswer(
        Guid Id, CallType Type, CallRole Role, CallState State, bool Missed, bool New, DateTimeOffset StartedAt, OtherUser? OtherUser, bool CanCall,
        CallFailure? Failure, CallEndReason? EndReason);

    /// <param name="Revision">As in <see cref="SituationAnswer"/>. Name it when the user has seen or clears this history.</param>
    /// <param name="Calls">At most 50, newest first.</param>
    /// <param name="More">There are older ones. Ask again with the ID of the last call as <c>before</c>.</param>
    /// <param name="NewMissed">How many missed calls are new, also if they are not among these.</param>
    public sealed record HistoryAnswer(long Revision, IReadOnlyList<PastCallAnswer> Calls, bool More, int NewMissed);

    /// <param name="Revision">Of the history that the user has before their eyes.</param>
    public sealed record SeenRequest(long? Revision);

    internal static void MapCallEndpoints(this RouteGroupBuilder api)
    {
        Change(api.MapPost("/calls", StartAsync).RequireRateLimiting(ClientLimits.Calls))
            .WithName("StartCall").WithSummary("Call another user")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapGet("/calls", HistoryAsync).WithName("CallHistory").WithSummary("The own calls that are over")
            .WithDescription("Newest first. `missed=true` gives only missed calls, `before` only calls older than the one with this ID. "
                + "When the revision of the user has grown, there can be new ones.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        Change(api.MapPost("/calls/seen", SeenAsync), canBeUnknown: false).WithName("CallHistorySeen").WithSummary("Say that the user has seen the missed calls")
            .WithDescription("They are not new any more, on all devices. If the history has changed since `revision`, nothing happens (`history-changed`): fetch it again first.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        Change(api.MapDelete("/calls", ClearHistoryAsync), canBeUnknown: false).WithName("ClearCallHistory").WithSummary("Clear the own history")
            .WithDescription("Calls that are over disappear for the own user, on all devices. The other people keep them in their history. "
                + "With `revision`, nothing is cleared if the history has changed since (`history-changed`), so that no missed call disappears unseen.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        api.MapGet("/calls/current", CurrentAsync).WithName("CurrentCall").WithSummary("What is true now for the own user");
        api.MapGet("/calls/{id:guid}", FindAsync).WithName("OneCall").WithSummary("One call, also if it is over")
            .Produces<OneCallAnswer>().ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("/calls/{id:guid}/join", JoinAsync).WithName("JoinMeeting").WithSummary("A link of this device's own to the meeting of a call that is ready")
            .WithDescription("For every device of the two users, also one that did not take the call. Each request is a new link and a connection "
                + "of its own; open it right away, it can be used to enter for 15 minutes. After `503` the call is still `ready`: ask again.")
            .Produces<JoinAnswer>().ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<RefusedAnswer>(StatusCodes.Status409Conflict, Problem)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        api.MapPost("/calls/{id:guid}/join-elsewhere", ElsewhereAsync).RequireRateLimiting(ClientLimits.MediaCredentials)
            .WithName("JoinElsewhere").WithSummary("A personal link to the meeting for another browser, which needs no Nexus")
            .WithDescription("The same user, a connection of its own, camera, microphone and sound off; valid to enter for 5 minutes. "
                + "Anyone with the link can join as the user meanwhile: show it on request only. Not an invitation.")
            .Produces<ElsewhereAnswer>().ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<RefusedAnswer>(StatusCodes.Status409Conflict, Problem)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        api.MapPost("/calls/{id:guid}/media-credentials", MediaCredentialsAsync).RequireRateLimiting(ClientLimits.MediaCredentials)
            .WithName("MediaCredentials").WithSummary("Enter the meeting of a call that is ready with a client of your own")
            .WithDescription("Instead of the link, under the same conditions. Ask right before entering: each request is a connection of its own. "
                + "After `503` the call is still `ready`: ask again, or open the link.")
            .Produces<MediaCredentialsAnswer>().ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<RefusedAnswer>(StatusCodes.Status409Conflict, Problem)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        foreach ((string path, CallAction action, string summary) in Commands)
        {
            Change(api.MapPost($"/calls/{{id:guid}}/{path}", async (Guid id, CallService calls, TimeProvider time, HttpContext context) =>
                Answer(await calls.ActAsync(context.Device(), id, action, context.RequestAborted).ConfigureAwait(false), time)))
                .WithName(action.ToString()).WithSummary(summary);
        }

        static RouteHandlerBuilder Change(RouteHandlerBuilder endpoint, bool canBeUnknown = true)
        {
            endpoint.Produces<ActionAnswer>().Produces<RefusedAnswer>(StatusCodes.Status409Conflict, Problem);
            return canBeUnknown ? endpoint.ProducesProblem(StatusCodes.Status404NotFound) : endpoint;
        }
    }

    /// <summary>The commands on a call: <c>POST /calls/{id}/{path}</c>. The published table of call states names them so.</summary>
    internal static readonly IReadOnlyList<(string Path, CallAction Action, string Summary)> Commands =
    [
        ("ringing", CallAction.ReportRinging, "Say that this device has begun to present the call"),
        ("notified", CallAction.ReportNotified, "Say that the system of this device shows the call while the app is closed"),
        ("accept", CallAction.Accept, "Accept on this device"),
        ("decline", CallAction.Decline, "Decline for all devices"),
        ("cancel", CallAction.Cancel, "Cancel an own call"),
        ("hang-up", CallAction.HangUp, "End the call and its meeting, for both"),
    ];

    private static async Task<IResult> StartAsync(StartRequest request, CallService calls, TimeProvider time, HttpContext context) =>
        request is not { RequestId: { } requestId, UserId: { } user, Type: { } type }
            ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidCall, "A call needs requestId, userId and type.")
            : Answer(await calls.StartAsync(context.Device(), new StartOrder(requestId, user, type, request.EndCall), context.RequestAborted).ConfigureAwait(false), time);

    private static async Task<SituationAnswer> CurrentAsync(CallService calls, TimeProvider time, HttpContext context)
    {
        Situation situation = await calls.SituationAsync(context.Device(), context.RequestAborted).ConfigureAwait(false);
        return new SituationAnswer(situation.Revision, situation.SettingsVersion, Answer(situation.Current, time));
    }

    private static async Task<HistoryAnswer> HistoryAsync(CallService calls, HttpContext context, bool missed = false, Guid? before = null)
    {
        PastCalls past = await calls.HistoryAsync(context.Device(), missed, before, context.RequestAborted).ConfigureAwait(false);
        return new HistoryAnswer(
            past.Revision,
            [.. past.Calls.Select(call => new PastCallAnswer(
                call.Id, call.Type, call.Role, call.State, call.Missed, call.New, call.StartedAt,
                call.Other is { } other ? new OtherUser(other.Id, other.DisplayName, other.Picture) : null, call.Other?.CanBeCalled ?? false, call.Failure, call.EndReason))],
            past.More, past.NewMissed);
    }

    private static async Task<IResult> SeenAsync(SeenRequest request, CallService calls, TimeProvider time, HttpContext context) =>
        request.Revision is not { } revision
            ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidCall, "Say which revision of the history was seen.")
            : Answer(await calls.HistorySeenAsync(context.Device(), revision, context.RequestAborted).ConfigureAwait(false), time);

    private static async Task<IResult> ClearHistoryAsync(CallService calls, TimeProvider time, HttpContext context, long? revision = null) =>
        Answer(await calls.ClearHistoryAsync(context.Device(), revision, context.RequestAborted).ConfigureAwait(false), time);

    private static async Task<IResult> FindAsync(Guid id, CallService calls, TimeProvider time, HttpContext context) =>
        Answer(await calls.FindAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false), time) is { } call
            ? TypedResults.Ok(new OneCallAnswer(call))
            : UnknownCall();

    private static async Task<IResult> JoinAsync(Guid id, JoinRequest? request, MeetingJoining joining, TimeProvider time, HttpContext context)
    {
        JoinOutcome joined = await joining.JoinAsync(context.Device(), id, request?.OnLeave ?? Departure.Close, context.RequestAborted).ConfigureAwait(false);
        return joined.Admission is null ? Answer(joined.Result, time)
            : joined.Admission.Link is { } link
                ? TypedResults.Ok(new JoinAnswer(link, joined.Additional, (int)MeetingJoining.LinkLifetime.TotalSeconds))
            : NotAdmitted(joined.Admission, context, "Not available at the moment. Try again.");
    }

    private static async Task<IResult> ElsewhereAsync(Guid id, MeetingJoining joining, TimeProvider time, HttpContext context)
    {
        JoinOutcome joined = await joining.ElsewhereAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false);
        return joined.Admission is null ? Answer(joined.Result, time)
            : joined.Admission.Link is { } link ? TypedResults.Ok(new ElsewhereAnswer(link, (int)MeetingJoining.ElsewhereLifetime.TotalSeconds))
            : NotAdmitted(joined.Admission, context, "Not available at the moment. Try again.");
    }

    private static async Task<IResult> MediaCredentialsAsync(Guid id, MeetingJoining joining, TimeProvider time, HttpContext context)
    {
        JoinOutcome joined = await joining.CredentialsAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false);
        return joined.Admission is null ? Answer(joined.Result, time)
            : joined.Admission.Credentials is { } credentials
                ? TypedResults.Ok(new MediaCredentialsAnswer(credentials.ServerUrl, credentials.AccessToken, credentials.ExpiresInSeconds))
            : NotAdmitted(joined.Admission, context, "Not available at the moment. Try again, or open the link.");
    }

    /// <summary>The call is ready, but Meety let nobody in now: the client asks again. A full meeting has a place again only
    /// when somebody leaves, so it is told apart and asked about less often.</summary>
    private static ProblemHttpResult NotAdmitted(AdmissionAnswer admission, HttpContext context, string title)
    {
        context.Response.Headers.RetryAfter = admission.Failure is AdmissionFailure.Full ? "10" : "2";
        return admission.Failure switch
        {
            AdmissionFailure.Busy => Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.Busy, "Busy. Try again."),
            AdmissionFailure.Full => Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.MeetingFull,
                "The meeting is full. Try again when someone leaves."),
            _ => Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.Unavailable, title),
        };
    }

    private static IResult Answer(CallResult result, TimeProvider time)
    {
        ActionAnswer? now = result.Situation is { } situation
            ? new ActionAnswer(situation.Revision, situation.SettingsVersion, Answer(situation.Current, time), Answer(result.Call, time))
            : null;
        return result.Outcome switch
        {
            CallOutcome.Done => TypedResults.Ok(now),
            CallOutcome.UnknownCall => UnknownCall(),
            CallOutcome.UnknownUser => Problems.Create(StatusCodes.Status404NotFound, Problems.UserNotFound, "There is no such user."),
            CallOutcome.Refused => Conflict(Problems.CallMovedOn, "The call has moved on."),
            CallOutcome.InACall => Conflict(Problems.InACall, "You are in a call."),
            CallOutcome.HistoryChanged => Conflict(Problems.HistoryChanged, "There are newer calls. Fetch the history again."),
            CallOutcome.RequestIdReused => Conflict(Problems.RequestIdReused, "This request ID was used for another call."),
            _ => throw new InvalidOperationException($"No answer for {result.Outcome}."),
        };

        // With the same content as a success, so that the client can go on from here.
        IResult Conflict(string type, string title) => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict, type: type, title: title,
            extensions: new Dictionary<string, object?> { ["revision"] = now!.Revision, ["settingsVersion"] = now.SettingsVersion, ["current"] = now.Current, ["call"] = now.Call });
    }

    /// <summary>The same for a call of other people as for one that does not exist.</summary>
    private static ProblemHttpResult UnknownCall() => Problems.Create(StatusCodes.Status404NotFound, Problems.CallNotFound, "There is no such call.");

    private static CallAnswer? Answer(CallView? call, TimeProvider time) => call is null ? null : new CallAnswer(
        call.Id, call.Version, call.Type, call.Role, call.State, new OtherUser(call.OtherUserId, call.OtherDisplayName, call.OtherPicture),
        call.Deadline is { } deadline ? Math.Max(0, (int)(deadline - time.GetUtcNow()).TotalSeconds) : null, call.OnThisDevice, call.Failure, call.EndReason);
}
