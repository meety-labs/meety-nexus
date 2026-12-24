using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Meetings;

/// <summary>How often the cleanup looks at Meety's listing.</summary>
public sealed record CleanupTimes
{
    public TimeSpan Between { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>A meeting without a call is left alone this long: beyond any time to create one.</summary>
    public TimeSpan OrphanAfter { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>Ends meetings of this integration that no call needs any more: their end was lost, or a restored database
/// does not know them. Only <c>call:</c> meetings; ad hoc and planned ones are never touched. A listing can be stale by the
/// time it is read, so nothing rests on it alone: a mismatch is confirmed by the meeting's status, and every decision is
/// made under the call's lock from the call as it is then. No lock is held while Meety is asked.</summary>
public sealed partial class MeetingCleanup(
    CallService calls, MeetyClient meety, DatabaseOwner owner, CleanupTimes times, TimeProvider time, ILogger<MeetingCleanup> logger)
    : BackgroundService
{
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                if (owner.Current is { } ownership)
                {
                    await CleanAsync(ownership, stoppingToken).ConfigureAwait(false);
                }

                await Task.Delay(times.Between, time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. The next start goes on.
        }
    }

    internal async Task CleanAsync(Ownership ownership, CancellationToken stoppingToken)
    {
        using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, ownership.Lost);
#pragma warning disable CA1031 // A database or a Meety that is away must not end the cleanup.
        try
        {
            if (await meety.ListAsync(ending.Token).ConfigureAwait(false) is not { } listed)
            {
                return; // No clear listing: nothing this round.
            }

            List<(ListedMeeting Meeting, Guid Call)> ours = [.. listed
                .Select(meeting => (Meeting: meeting, Call: MeetyNotifications.MeetingOfCall(meeting.Id)))
                .Where(pair => pair.Call is not null).Select(pair => (pair.Meeting, pair.Call!.Value))];
            Dictionary<Guid, (CallState State, string? Occurrence)> known =
                await calls.CallsOfMeetingsAsync([.. ours.Select(pair => pair.Call)], ending.Token).ConfigureAwait(false);
            foreach ((ListedMeeting meeting, Guid call) in ours)
            {
                await DecideAsync(ownership, meeting, call, known.TryGetValue(call, out var found) ? found : null, ending.Token).ConfigureAwait(false);
            }

            _failing = false;
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            // Another server may have the database now: no destructive step without ownership.
        }
        catch (Exception exception)
        {
            if (!_failing)
            {
                _failing = true;
                CannotClean(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    private async Task DecideAsync(Ownership ownership, ListedMeeting meeting, Guid call, (CallState State, string? Occurrence)? found, CancellationToken ending)
    {
        switch (found)
        {
            case null when time.GetUtcNow() - meeting.CreatedAt > times.OrphanAfter:
            case { State: var state } when CallRules.IsFinal(state):
                if (await calls.EndUnneededMeetingAsync(ownership, call, meeting.Occurrence, ending).ConfigureAwait(false))
                {
                    Ended(logger, found is null ? "has no call" : "belongs to a call that is over");
                }

                break;

            // A ready call whose recorded occurrence is not the listed one: the listing may be stale.
            case { State: CallState.Ready, Occurrence: { } recorded } when recorded != meeting.Occurrence:
                MeetingStatus status = await meety.StatusAsync(meeting.Id, ending).ConfigureAwait(false);
                if (status.Presence is MeetingPresence.Absent)
                {
                    await calls.MeetingOverAsync(ownership, call, ending).ConfigureAwait(false);
                }
                else if (status.Presence is MeetingPresence.Running && status.Occurrence != recorded)
                {
                    await calls.ReplacedMeetingAsync(ownership, call, recorded, status.Occurrence!, ending).ConfigureAwait(false);
                }

                break; // Running with the recorded one, or no clear answer: nothing.

                // Younger orphans, calls being provisioned, ready calls with this or no occurrence yet: kept.
        }
    }

    [LoggerMessage(EventId = 4103, Level = LogLevel.Information, Message = "A meeting of a call is ended: it {Why}")]
    private static partial void Ended(ILogger logger, string why);

    [LoggerMessage(EventId = 4104, Level = LogLevel.Warning, Message = "Meetings that no call needs cannot be cleaned up at the moment; trying again")]
    private static partial void CannotClean(ILogger logger, Exception exception);
}
