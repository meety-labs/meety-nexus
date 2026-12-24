using System.Collections.Concurrent;
using System.Diagnostics;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Wakes the worker as soon as a call has changed. Without it an accepted call would wait
/// for the next round.</summary>
public sealed class MeetingWakeUp : INotifier, IDisposable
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
            // The worker looks anyway.
        }
    }

    internal Task WaitAsync(TimeSpan atMost, CancellationToken cancellationToken) => _news.WaitAsync(atMost, cancellationToken);
}

/// <summary>Gets a meeting for every accepted call. It finds its work in the database, so it does
/// not matter whether the device that accepted is still there.</summary>
public sealed partial class MeetingWorker(
    CallService calls, MeetyClient meety, IOptions<CallOptions> options, MeetingWakeUp wakeUp, DatabaseOwner owner, TimeProvider time, ILogger<MeetingWorker> logger)
    : BackgroundService
{
    private const int MaxAtATime = 4;
    private static readonly TimeSpan Round = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Overtime = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private Ownership? _cleaned;
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                if (owner.Current is { } ownership)
                {
                    await LookAsync(ownership, stoppingToken).ConfigureAwait(false);
                }

                await wakeUp.WaitAsync(Round, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. What is not finished fails after the next start.
        }

        await Task.WhenAll(_running.Values).ConfigureAwait(false);
    }

    private async Task LookAsync(Ownership ownership, CancellationToken stoppingToken)
    {
#pragma warning disable CA1031 // A database that is away must not end the worker.
        try
        {
            if (ownership != _cleaned)
            {
                // Nobody knows whether Meety has created these meetings: asking again finds them.
                await calls.RetryInterruptedAsync(ownership, stoppingToken).ConfigureAwait(false);
                _cleaned = ownership;
            }

            int free = MaxAtATime - _running.Count;
            foreach (Guid call in free > 0 ? await calls.WithoutMeetingAsync([.. _running.Keys], free, stoppingToken).ConfigureAwait(false) : [])
            {
                _running[call] = Task.CompletedTask; // Before it starts, because it removes itself.
                Task work = CreateAsync(call, ownership, stoppingToken);
                _running.TryUpdate(call, work, Task.CompletedTask);
            }

            _failing = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!_failing)
            {
                _failing = true;
                CannotLook(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    /// <summary>Belongs to one ownership from beginning to end. When that is lost, nobody is asked any more,
    /// and an answer that still comes is not used: another server may have the database, or it was restored.
    /// Whoever owns the database next asks again within the call's deadline.</summary>
    private async Task CreateAsync(Guid call, Ownership ownership, CancellationToken stoppingToken)
    {
        await Task.Yield();
        using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, ownership.Lost);
        using Activity? trace = Traces.Source.StartActivity("nexus.meeting.create");
        trace?.SetTag(Traces.CallId, call);
#pragma warning disable CA1031 // One call must not end the worker. Its deadline ends the call.
        try
        {
            // Saved first: if Nexus stops now, the meeting is not asked for a second time.
            if (await calls.BeginMeetingAsync(ownership, call, ending.Token).ConfigureAwait(false) is var (_, deadline))
            {
                // Somewhat longer than the call may last, so that Nexus ends it first; Meety's maximum still applies.
                // Without a time limit of Nexus, Meety's own applies.
                CallMeetingRequest request = new(
                    MeetyClient.ReferenceOf(call), deadline, options.Value.ReadyMinutes > 0 ? TimeSpan.FromMinutes(options.Value.ReadyMinutes) + Overtime : null);
                (string? occurrence, CallFailure? failure) = await meety.CreateForCallAsync(request, ending.Token).ConfigureAwait(false);
                trace?.SetTag("nexus.outcome", failure?.ToString() ?? "Created");
                await SaveAsync(ownership, call, occurrence, failure ?? CallFailure.Unavailable, deadline, ending.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            trace?.SetTag("nexus.outcome", "GivenUp");
        }
        catch (Exception exception)
        {
            Failed(logger, exception, call);
        }
#pragma warning restore CA1031
        finally
        {
            _running.TryRemove(call, out _);
            wakeUp.Wake(); // There is room for another one.
        }
    }

    /// <summary>The meeting exists already, so a database that is busy for a moment must not waste it.</summary>
    private async Task SaveAsync(
        Ownership ownership, Guid call, string? occurrence, CallFailure failure, DateTimeOffset deadline, CancellationToken ending)
    {
        while (true)
        {
            try
            {
                await (occurrence is null
                    ? calls.MeetingFailedAsync(ownership, call, failure, ending)
                    : calls.MeetingCreatedAsync(ownership, call, occurrence, ending)).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (exception is ChangeRefusedException or ChangeUncertainException && time.GetUtcNow() < deadline)
            {
                await Task.Delay(Round, ending).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 4100, Level = LogLevel.Warning, Message = "Accepted calls get no meeting at the moment; trying again")]
    private static partial void CannotLook(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4101, Level = LogLevel.Error, Message = "Call {CallId} gets no meeting")]
    private static partial void Failed(ILogger logger, Exception exception, Guid callId);
}
