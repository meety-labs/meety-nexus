using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Meetings;

/// <summary>How often Meety is asked about the meetings of calls. Its guide allows no more than this.</summary>
public sealed record WatchTimes
{
    public TimeSpan Between { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>Ends calls whose meeting is over, so that nobody stays "in a call" who has forgotten to hang up. Only
/// a clear answer counts: if Meety is away, or does not know, the call goes on.</summary>
public sealed partial class MeetingWatcher(
    CallService calls, MeetyClient meety, DatabaseOwner owner, WatchTimes times, ILogger<MeetingWatcher> logger) : BackgroundService
{
    private bool _failing;
    private bool _unclear;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(times.Between);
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

            // One after the other: Meety answers only a few of these questions at a time.
            foreach ((Guid call, string? occurrence) in await calls.WithMeetingAsync(times.Between, ending.Token).ConfigureAwait(false))
            {
                MeetingStatus status = await meety.StatusAsync(MeetyClient.ReferenceOf(call), ending.Token).ConfigureAwait(false);
                switch (status.Presence)
                {
                    // One name, one meeting: another occurrence means that the call's own has ended.
                    case MeetingPresence.Absent:
                    case MeetingPresence.Running when occurrence is not null && status.Occurrence != occurrence:
                        await calls.MeetingOverAsync(ownership, call, ending.Token).ConfigureAwait(false);
                        break;
                    case MeetingPresence.Running when occurrence is null:
                        await calls.OccurrenceSeenAsync(ownership, call, status.Occurrence!, ending.Token).ConfigureAwait(false);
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

            // Once, until a whole round is clear again.
            if (unclear is not null && !_unclear)
            {
                Unclear(logger, unclear);
            }

            _unclear = unclear is not null;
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

    [LoggerMessage(EventId = 4300, Level = LogLevel.Warning, Message = "It cannot be checked at the moment whether the meetings of calls are over; trying again")]
    private static partial void CannotLook(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4301, Level = LogLevel.Warning,
        Message = "Meety does not say whether a meeting is still running ({Reason}). Until it does, such calls end only when somebody hangs up or their time is over")]
    private static partial void Unclear(ILogger logger, string reason);
}
