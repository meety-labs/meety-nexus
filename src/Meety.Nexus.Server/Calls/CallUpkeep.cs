using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Calls;

/// <summary>Once an hour deletes the calls that nobody may see any more. A loop of its own, so a long backlog never
/// delays the <see cref="DeadlineTimer"/>, which ends calls on time; each batch locks only its own few people.</summary>
public sealed partial class CallUpkeep(CallService calls, DatabaseOwner owner, TimeProvider time, ILogger<CallUpkeep> logger) : BackgroundService
{
    /// <summary>How often it looks at the clock; the clock can be moved in tests.</summary>
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan BetweenCleanups = TimeSpan.FromHours(1);

    private DateTimeOffset _nextCleanup;
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Round);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (owner.Current is not null && time.GetUtcNow() >= _nextCleanup)
                {
                    await CleanAsync(stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. What is left goes in the next hour after the start.
        }
    }

    private async Task CleanAsync(CancellationToken stoppingToken)
    {
#pragma warning disable CA1031 // A database that is away must not end the loop.
        try
        {
            await calls.DeleteOldAsync(stoppingToken).ConfigureAwait(false);
            _nextCleanup = time.GetUtcNow() + BetweenCleanups;
            _failing = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!_failing)
            {
                _failing = true;
                CannotDelete(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "Old calls cannot be deleted at the moment; trying again")]
    private static partial void CannotDelete(ILogger logger, Exception exception);
}
