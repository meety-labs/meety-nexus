using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Calls;

public enum CallRole
{
    Caller,
    Recipient,
}

public enum CallAction
{
    /// <summary>A device says that it presents the call.</summary>
    ReportRinging,

    /// <summary>A device says that its system shows the call while the app is closed.</summary>
    ReportNotified,

    Accept,
    Decline,

    /// <summary>The caller gives up before there is a meeting.</summary>
    Cancel,

    /// <summary>Either of them ends an answered call.</summary>
    HangUp,
}

public enum Verdict
{
    /// <summary>The action has changed the call.</summary>
    Done,

    /// <summary>Somebody repeats what has been done already. That is a success too.</summary>
    AlreadyDone,

    /// <summary>Something else was first, or this person cannot do that.</summary>
    Refused,
}

/// <summary>The part of a call that the rules decide about.</summary>
public sealed record CallProgress(CallState State, int Version, DateTimeOffset? Deadline)
{
    public Guid? AcceptingDevice { get; init; }

    public DateTimeOffset? AcceptedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Only for <see cref="CallState.Failed"/>.</summary>
    public CallFailure? Failure { get; init; }

    /// <summary>Only for <see cref="CallState.Ended"/>.</summary>
    public CallEndReason? EndReason { get; init; }

    public bool IsFinal => CallRules.IsFinal(State);
}

/// <summary>What may happen to a call. Only a calculation: call, action and time go in, the new call
/// comes out. A call never goes back to an earlier state.</summary>
public static class CallRules
{
    public static bool IsFinal(CallState state) => state >= CallState.Busy;

    public static CallProgress New(DateTimeOffset now, CallOptions times)
    {
        ArgumentNullException.ThrowIfNull(times);
        return new CallProgress(CallState.Connecting, 1, now.AddSeconds(times.ConnectingSeconds));
    }

    public static CallProgress NewBusy(DateTimeOffset now) => new(CallState.Busy, 1, null) { EndedAt = now };

    /// <summary>Every look at a call begins with this: at the deadline or later it has ended, even if
    /// nobody has noticed yet. It ended at the deadline, not when it was noticed.</summary>
    public static CallProgress AtTime(CallProgress call, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Deadline is { } deadline && now >= deadline
            ? call.State switch
            {
                CallState.Connecting => End(call, deadline, CallState.Unavailable),
                CallState.Notified or CallState.Ringing => End(call, deadline, CallState.Missed),
                CallState.Provisioning => End(call, deadline, CallState.Failed) with { Failure = CallFailure.Unavailable },
                CallState.Ready => End(call, deadline, CallState.Ended) with { EndReason = CallEndReason.TimeLimit },
                _ => throw new InvalidOperationException($"{call.State} has no deadline."),
            }
            : call;
    }

    /// <summary>Meety has answered. If the call is over meanwhile, nobody gets the meeting.</summary>
    /// <param name="call">The call after <see cref="AtTime"/>.</param>
    /// <param name="failure"><c>null</c> if there is a meeting.</param>
    /// <param name="now">When, taken after waiting for the locks.</param>
    /// <param name="times">How long the call may stay ready.</param>
    public static (CallProgress Call, Verdict Verdict) MeetingAnswered(CallProgress call, CallFailure? failure, DateTimeOffset now, CallOptions times)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(times);
        return (call.State, failure) switch
        {
            (CallState.Provisioning, null) => (Next(call, CallState.Ready, times.ReadyMinutes > 0 ? now.AddMinutes(times.ReadyMinutes) : null), Verdict.Done),
            (CallState.Provisioning, _) => (End(call, now, CallState.Failed) with { Failure = failure }, Verdict.Done),
            _ => (call, Verdict.Refused),
        };
    }

    /// <summary>Ends a call that is ready without any of the two having hung up. Every other call stays as it is.</summary>
    /// <param name="call">The call after <see cref="AtTime"/>.</param>
    /// <param name="reason">What has happened.</param>
    /// <param name="now">When, taken after waiting for the locks.</param>
    public static (CallProgress Call, Verdict Verdict) EndReady(CallProgress call, CallEndReason reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.State is CallState.Ready
            ? (End(call, now, CallState.Ended) with { EndReason = reason }, Verdict.Done)
            : (call, Verdict.Refused);
    }

    /// <param name="call">The call after <see cref="AtTime"/>.</param>
    /// <param name="action">What somebody wants.</param>
    /// <param name="role">Who.</param>
    /// <param name="device">With which device.</param>
    /// <param name="now">When, taken after waiting for the locks.</param>
    /// <param name="times">How long the next state lasts.</param>
    public static (CallProgress Call, Verdict Verdict) Apply(
        CallProgress call, CallAction action, CallRole role, Guid device, DateTimeOffset now, CallOptions times)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(times);
        return (action, role, call.State) switch
        {
            (CallAction.ReportRinging, CallRole.Recipient, CallState.Connecting) =>
                Done(Next(call, CallState.Ringing, now.AddSeconds(times.RingingSeconds))),
            (CallAction.ReportNotified, CallRole.Recipient, CallState.Connecting) =>
                Done(Next(call, CallState.Notified, now.AddSeconds(times.RingingSeconds))),

            // Another report, also from another device, does not give more time.
            (CallAction.ReportRinging, CallRole.Recipient, CallState.Notified) => Done(Next(call, CallState.Ringing, call.Deadline!.Value)),
            (CallAction.ReportRinging, CallRole.Recipient, CallState.Ringing) => Same(),
            (CallAction.ReportNotified, CallRole.Recipient, CallState.Notified or CallState.Ringing) => Same(),

            // Also without a report: whoever accepts has evidently seen the call.
            (CallAction.Accept, CallRole.Recipient, CallState.Connecting or CallState.Notified or CallState.Ringing) =>
                Done(Next(call, CallState.Provisioning, now.AddSeconds(times.ProvisioningSeconds)) with { AcceptingDevice = device, AcceptedAt = now }),
            (CallAction.Accept, CallRole.Recipient, CallState.Provisioning or CallState.Ready) when call.AcceptingDevice == device => Same(),

            (CallAction.Decline, CallRole.Recipient, CallState.Connecting or CallState.Notified or CallState.Ringing) => Done(End(call, now, CallState.Declined)),
            (CallAction.Decline, CallRole.Recipient, CallState.Declined) => Same(),

            (CallAction.Cancel, CallRole.Caller, CallState.Connecting or CallState.Notified or CallState.Ringing or CallState.Provisioning) =>
                Done(End(call, now, CallState.Cancelled)),
            (CallAction.Cancel, CallRole.Caller, CallState.Cancelled) => Same(),

            (CallAction.HangUp, _, CallState.Provisioning) => Done(End(call, now, CallState.Cancelled)),
            (CallAction.HangUp, _, CallState.Ready) => Done(End(call, now, CallState.Ended) with { EndReason = CallEndReason.HungUp }),
            (CallAction.HangUp, _, CallState.Cancelled or CallState.Ended) => Same(),

            _ => (call, Verdict.Refused),
        };

        static (CallProgress, Verdict) Done(CallProgress changed) => (changed, Verdict.Done);
        (CallProgress, Verdict) Same() => (call, Verdict.AlreadyDone);
    }

    private static CallProgress Next(CallProgress call, CallState state, DateTimeOffset? deadline) =>
        call with { State = state, Version = call.Version + 1, Deadline = deadline };

    private static CallProgress End(CallProgress call, DateTimeOffset at, CallState state) =>
        call with { State = state, Version = call.Version + 1, Deadline = null, AcceptingDevice = null, EndedAt = at };
}
