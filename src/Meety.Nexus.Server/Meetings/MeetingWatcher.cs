using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>How often Meety is asked about the meetings of calls. Its guide allows no more than this.</summary>
public sealed record WatchTimes
{
    /// <summary>Between two readings of a call's meeting, the reconciliation for notifications that were lost.</summary>
    public TimeSpan Between { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Between two readings at a deadline while Meety cannot answer.</summary>
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How often the watcher looks which calls are due.</summary>
    public TimeSpan Tick => Between < TimeSpan.FromSeconds(1) ? Between : TimeSpan.FromSeconds(1);
}

/// <summary>Calls whose meeting a notification has said something about: the watcher reads them at its next look.</summary>
public sealed class MeetingReadings
{
    private readonly Lock _lock = new();
    private HashSet<Guid> _calls = [];

    /// <summary>Several notifications about one meeting lead to one reading.</summary>
    public void Ask(Guid call)
    {
        lock (_lock)
        {
            _calls.Add(call);
        }
    }

    internal HashSet<Guid> Take()
    {
        lock (_lock)
        {
            (HashSet<Guid> taken, _calls) = (_calls, []);
            return taken;
        }
    }
}

/// <summary>Keeps ready calls in step with their meetings: ends a call whose meeting is over, and one whose second party
/// did not come or left while the other was there. Only a clear answer counts: if Meety is away, or does not know, the call
/// goes on. Each meeting is read every <see cref="WatchTimes.Between"/>, and once more at a deadline of the call.</summary>
public sealed partial class MeetingWatcher(
    CallService calls, MeetyClient meety, DatabaseOwner owner, WatchTimes times, IOptions<CallOptions> options, MeetingReadings wanted,
    TimeProvider time, ILogger<MeetingWatcher> logger) : BackgroundService
{
    private Dictionary<Guid, DateTimeOffset> _asked = [];
    private bool _failing;
    private bool _unclear;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(times.Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (owner.Current is { } ownership)
                {
                    await LookAsync(ownership, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. The next start goes on.
        }
    }

    private async Task LookAsync(Ownership ownership, CancellationToken stoppingToken)
    {
        using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, ownership.Lost);
#pragma warning disable CA1031 // A database that is away must not end the watcher.
        try
        {
            string? unclear = null;
            bool asked = false;
            HashSet<Guid> nudged = wanted.Take();
            List<ReadyCall> ready = await calls.ReadyAsync(ending.Token).ConfigureAwait(false);
            Dictionary<Guid, DateTimeOffset> before = _asked;
            _asked = ready.Where(call => before.ContainsKey(call.Id)).ToDictionary(call => call.Id, call => before[call.Id]);

            // One after the other: Meety answers only a few of these questions at a time.
            foreach (ReadyCall call in ready)
            {
                DateTimeOffset now = time.GetUtcNow();
                if (!nudged.Contains(call.Id) && !IsDue(call, _asked.TryGetValue(call.Id, out DateTimeOffset last) ? last : call.ReadyAt, now))
                {
                    continue;
                }

                asked = true;
                _asked[call.Id] = now;
                MeetingStatus status = await meety.StatusAsync(MeetyClient.ReferenceOf(call.Id), ending.Token).ConfigureAwait(false);
                switch (status.Presence)
                {
                    case MeetingPresence.Absent:
                        await calls.MeetingOverAsync(ownership, call.Id, ending.Token).ConfigureAwait(false);
                        break;

                    // One name, one meeting: another occurrence means that the call's own has ended.
                    case MeetingPresence.Running when call.Occurrence is { } recorded && status.Occurrence != recorded:
                        await calls.ReplacedMeetingAsync(ownership, call.Id, recorded, status.Occurrence!, ending.Token).ConfigureAwait(false);
                        break;
                    case MeetingPresence.Running:
                        await calls.PresenceSeenAsync(
                            ownership, call.Id, status.Occurrence!, IsHere(status, call.CallerParticipant), IsHere(status, call.RecipientParticipant), ending.Token)
                            .ConfigureAwait(false);
                        break;
                    case MeetingPresence.NoAnswer:
                        unclear ??= status.Reason;
                        break;
                }

                if (status.Away)
                {
                    break; // It would not say more about the others now.
                }
            }

            // Once, until a round with questions is clear again.
            if (unclear is not null && !_unclear)
            {
                Unclear(logger, unclear);
            }

            _unclear = asked ? unclear is not null : _unclear;
            _failing = false;
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            // Another server may have the database now.
        }
        catch (Exception exception)
        {
            if (!_failing)
            {
                _failing = true;
                CannotLook(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    /// <summary>Every <see cref="WatchTimes.Between"/>; at a deadline once, and while Meety cannot answer every
    /// <see cref="WatchTimes.Retry"/>.</summary>
    private bool IsDue(ReadyCall call, DateTimeOffset last, DateTimeOffset now) =>
        now >= last + times.Between
        || (CallPresence.NextDecision(call.Caller, call.Recipient, call.ReadyAt, options.Value) is { } decision
            && now >= decision && (last < decision || now >= last + times.Retry));

    /// <summary>A party that was never admitted cannot be there.</summary>
    private static bool IsHere(MeetingStatus status, string? participant) =>
        participant is not null && status.Connections.Any(connection => connection.Participant == participant);

    [LoggerMessage(EventId = 4300, Level = LogLevel.Warning, Message = "It cannot be checked at the moment whether the meetings of calls are over; trying again")]
    private static partial void CannotLook(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4301, Level = LogLevel.Warning,
        Message = "Meety does not say whether a meeting is still running ({Reason}). Until it does, such calls end only when somebody hangs up or their time is over")]
    private static partial void Unclear(ILogger logger, string reason);
}
