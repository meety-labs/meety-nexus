namespace Meety.Nexus.Server.Calls;

/// <summary>What Nexus knows of one of the two in the meeting: present while at least one of its connections is there.</summary>
/// <param name="Joined">It has been seen in the meeting at least once.</param>
/// <param name="AbsentSince">Since when it has been seen without a connection, after it had joined.</param>
public sealed record PartyPresence(bool Joined, DateTimeOffset? AbsentSince)
{
    public static readonly PartyPresence NotYet = new(false, null);

    /// <summary>As far as the last reading says.</summary>
    public bool IsHere => Joined && AbsentSince is null;
}

/// <summary>Keeps a call in step with its meeting. Only a calculation, and only with what a reading of Meety has shown:
/// a party that joined and left between two readings was never seen. Nobody is absent because Meety did not answer.</summary>
public static class CallPresence
{
    /// <summary>A reading of the meeting.</summary>
    /// <param name="caller">Before the reading.</param>
    /// <param name="recipient">Before the reading.</param>
    /// <param name="callerHere">The reading lists a connection of the caller.</param>
    /// <param name="recipientHere">The reading lists a connection of the recipient.</param>
    /// <param name="readyAt">When the call became ready; the allowance counts from then.</param>
    /// <param name="now">When the reading was made.</param>
    /// <param name="times">Allowance and absence.</param>
    /// <returns>Both after the reading, and whether the call ends because one of the two is absent.</returns>
    public static (PartyPresence Caller, PartyPresence Recipient, bool Absent) Observe(
        PartyPresence caller, PartyPresence recipient, bool callerHere, bool recipientHere, DateTimeOffset readyAt, DateTimeOffset now, CallOptions times)
    {
        ArgumentNullException.ThrowIfNull(times);
        PartyPresence callerNow = Seen(caller, callerHere, now);
        PartyPresence recipientNow = Seen(recipient, recipientHere, now);
        bool absent = (callerHere && Gone(recipientNow, readyAt, now, times)) || (recipientHere && Gone(callerNow, readyAt, now, times));
        return (callerNow, recipientNow, absent);
    }

    /// <summary>When a reading may end the call, as far as the last one says: only while the other one is there.</summary>
    public static DateTimeOffset? NextDecision(PartyPresence caller, PartyPresence recipient, DateTimeOffset readyAt, CallOptions times)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(times);
        DateTimeOffset? callerDue = recipient.IsHere ? Due(caller, readyAt, times) : null;
        DateTimeOffset? recipientDue = caller.IsHere ? Due(recipient, readyAt, times) : null;
        return (callerDue, recipientDue) switch
        {
            ({ } a, { } b) => a < b ? a : b,
            ({ } a, null) => a,
            (null, var b) => b,
        };
    }

    private static PartyPresence Seen(PartyPresence before, bool here, DateTimeOffset now) => here
        ? new PartyPresence(true, null)
        : before.Joined && before.AbsentSince is null ? before with { AbsentSince = now } : before;

    private static bool Gone(PartyPresence party, DateTimeOffset readyAt, DateTimeOffset now, CallOptions times) =>
        Due(party, readyAt, times) is { } due && now >= due;

    private static DateTimeOffset? Due(PartyPresence party, DateTimeOffset readyAt, CallOptions times) => party switch
    {
        { Joined: false } => readyAt.AddSeconds(times.JoinAllowanceSeconds),
        { AbsentSince: { } since } => since.AddSeconds(times.AbsenceSeconds),
        _ => null,
    };
}
