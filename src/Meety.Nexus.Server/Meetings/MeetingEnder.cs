using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Wakes the ender as soon as something has changed: an ended call has written its meeting's end.</summary>
public sealed class MeetingEndWakeUp : INotifier, IDisposable
{
    private readonly SemaphoreSlim _news = new(0, 1);

    public void Changed(IReadOnlyDictionary<Guid, long> revisions) => Wake();

    public void Uncertain(IReadOnlyCollection<Guid> users) => Wake();

    public void Dispose() => _news.Dispose();

    internal void Wake()
    {
        try
        {
            _news.Release();
        }
        catch (SemaphoreFullException)
        {
            // The ender looks anyway.
        }
    }

    internal Task WaitAsync(TimeSpan atMost, CancellationToken cancellationToken) => _news.WaitAsync(atMost, cancellationToken);
}

/// <summary>How long the ender waits.</summary>
public sealed record MeetingEndTimes
{
    /// <summary>Between two looks for work, if nothing wakes it earlier.</summary>
    public TimeSpan Round { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Before a meeting that Meety did not end is sent again.</summary>
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>Sends the ends of meetings that ended calls have written, until Meety confirms them. Ending is repeatable:
/// Meety answers <c>204</c> also when the meeting is gone. Works only for the owner of the database.</summary>
public sealed partial class MeetingEnder(
    IDbContextFactory<NexusDbContext> contexts, Changes changes, MeetyClient meety, MeetingEndWakeUp wakeUp, MeetingEndTimes times,
    DatabaseOwner owner, TimeProvider time, ILogger<MeetingEnder> logger) : BackgroundService
{
    private const int MaxPerRound = 20;

    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                if (owner.Current is { } ownership)
                {
                    await SendAsync(ownership, stoppingToken).ConfigureAwait(false);
                }

                await wakeUp.WaitAsync(times.Round, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. What is left is sent after the next start.
        }
    }

    private async Task SendAsync(Ownership ownership, CancellationToken stoppingToken)
    {
        using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, ownership.Lost);
#pragma warning disable CA1031 // A database or a Meety that is away must not end the ender.
        try
        {
            List<MeetingEnd> due;
            NexusDbContext database = await contexts.CreateDbContextAsync(ending.Token).ConfigureAwait(false);
            await using (database.ConfigureAwait(false))
            {
                DateTimeOffset now = time.GetUtcNow();
                due = await database.MeetingEnds.AsNoTracking().Where(end => end.NextAttemptAt <= now).OrderBy(end => end.CreatedAt).Take(MaxPerRound)
                    .ToListAsync(ending.Token).ConfigureAwait(false);
            }

            foreach (MeetingEnd end in due)
            {
                bool ended = await meety.EndAsync(end.Reference, end.Occurrence, ending.Token).ConfigureAwait(false);
                DateTimeOffset next = time.GetUtcNow() + times.Retry;
                await changes.RunAsync([], async change =>
                {
                    await (ended
                        ? change.Database.MeetingEnds.Where(row => row.Id == end.Id).ExecuteDeleteAsync(CancellationToken.None)
                        : change.Database.MeetingEnds.Where(row => row.Id == end.Id)
                            .ExecuteUpdateAsync(set => set.SetProperty(row => row.NextAttemptAt, next), CancellationToken.None)).ConfigureAwait(false);
                    return true;
                }, ending.Token, ownership).ConfigureAwait(false);
            }

            _failing = false;
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            // Another server may have the database now; it sends what is left.
        }
        catch (Exception exception)
        {
            if (!_failing)
            {
                _failing = true;
                CannotSend(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(EventId = 4102, Level = LogLevel.Warning, Message = "Ended calls' meetings cannot be ended at the moment; trying again")]
    private static partial void CannotSend(ILogger logger, Exception exception);
}
