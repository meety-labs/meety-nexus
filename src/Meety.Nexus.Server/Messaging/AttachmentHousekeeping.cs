using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Keeps the file store in step with the database, once a minute: uploads that were cut off or never sent, and files
/// whose message, conversation or uploader went, become <see cref="AttachmentState.Deleting"/>; then their bytes are deleted
/// and after them their rows. Every step can be repeated, so a crash anywhere is repaired by the next round. Every hour a
/// share of the files is verified, and once a day the store is swept and old quarantine emptied (<see cref="FileChecks"/>).
/// Nothing is written to the store while it does not belong to this database.</summary>
public sealed partial class AttachmentHousekeeping(
    AttachmentStore store, Changes changes, FileChecks checks, DatabaseOwner owner, IOptions<AttachmentOptions> options, TimeProvider time,
    ILogger<AttachmentHousekeeping> logger) : BackgroundService
{
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan VerifyEvery = TimeSpan.FromHours(1);

    private static readonly TimeSpan SweepEvery = TimeSpan.FromDays(1);

    private DateTimeOffset _verifiedAt = DateTimeOffset.MinValue;

    private DateTimeOffset _sweepLookedAt = DateTimeOffset.MinValue;

    /// <summary>An upload that took longer than this was cut off.</summary>
    private static readonly TimeSpan UploadTime = TimeSpan.FromHours(1);

    private const int Batch = 100;

    /// <summary>Batches in one round at most, so that one round stays short.</summary>
    private const int Batches = 20;

    /// <summary>A file whose bytes could not be deleted is tried again after this; the others go on meanwhile.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);

    /// <summary>So many failures one after the other end the round: then the store itself is away.</summary>
    private const int FailuresInARow = 5;

    /// <summary>One round: the check of the store, the states, then the deletions.</summary>
    internal async Task CleanAsync(CancellationToken cancellationToken)
    {
        await store.CheckAsync(cancellationToken).ConfigureAwait(false);
        await MarkAsync(cancellationToken).ConfigureAwait(false);
        if (store.Available)
        {
            await DeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The checks that are due: verification every hour, the sweep once a day (looked at every hour, as the last sweep
    /// is in the database), each skipped while the store cannot be used.</summary>
    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (!store.Available)
        {
            return;
        }

        if (now - _verifiedAt >= VerifyEvery)
        {
            _verifiedAt = now;
            await checks.VerifyAsync(await checks.HourlyShareAsync(cancellationToken).ConfigureAwait(false), lostOnly: false, cancellationToken).ConfigureAwait(false);
        }

        if (now - _sweepLookedAt >= VerifyEvery)
        {
            _sweepLookedAt = now;
            SweepRecord last = await checks.ReadSweepAsync(cancellationToken).ConfigureAwait(false);
            if (last.SweptAt is null || now - last.SweptAt >= SweepEvery)
            {
                await checks.SweepAsync(dryRun: false, force: false, scheduled: true, cancellationToken).ConfigureAwait(false);
                await checks.EmptyExpiredQuarantineAsync(now, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using PeriodicTimer timer = new(Round);
        try
        {
            do
            {
#pragma warning disable CA1031 // A database or a store that is away must not end the timer.
                try
                {
                    if (owner.Current is not null)
                    {
                        await CleanAsync(stoppingToken).ConfigureAwait(false);
                        await CheckAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    CannotClean(logger, exception);
                }
#pragma warning restore CA1031
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Files that are to go: their state says so, in the database only.</summary>
    private Task<int> MarkAsync(CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        DateTimeOffset cutOff = change.Now - UploadTime;
        DateTimeOffset unsent = change.Now - TimeSpan.FromHours(options.Value.UnsentHours);
        return await change.Database.Attachments
            .Where(file =>
                (file.State == AttachmentState.Uploading && (file.StateSince < cutOff || file.ConversationId == null || file.UploaderId == null))
                || ((file.State == AttachmentState.Ready || file.State == AttachmentState.Lost)
                    && (file.ConversationId == null
                        || (file.AttachedAt == null && (file.CreatedAt < unsent || file.UploaderId == null))
                        || (file.AttachedAt != null && file.MessageId == null))))
            .ExecuteUpdateAsync(set => set.SetProperty(file => file.State, AttachmentState.Deleting).SetProperty(file => file.StateSince, change.Now),
                CancellationToken.None).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary>The bytes first, then the row: a row without bytes is harmless, bytes without a row are not. A file whose
    /// bytes cannot be deleted waits <see cref="RetryAfter"/> (its <c>StateSince</c> moves to then) and holds up no other.</summary>
    private async Task DeleteAsync(CancellationToken cancellationToken)
    {
        int failuresInARow = 0;
        for (int round = 0; round < Batches; round++)
        {
            var batch = await changes.RunAsync([], change => change.Database.Attachments
                .Where(file => file.State == AttachmentState.Deleting && file.StateSince <= change.Now)
                .OrderBy(file => file.StateSince)
                .Select(file => new { file.Id, file.StorageKey })
                .Take(Batch)
                .ToListAsync(CancellationToken.None), cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return;
            }

            List<Guid> gone = [];
            List<Guid> failed = [];
            foreach (var file in batch)
            {
#pragma warning disable CA1031 // One object that cannot be deleted must not hold up the others.
                try
                {
                    await store.Files.DeleteAsync(file.StorageKey, cancellationToken).ConfigureAwait(false);
                    gone.Add(file.Id);
                    failuresInARow = 0;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed.Add(file.Id);
                    CannotDelete(logger, file.Id, exception);
                    if (++failuresInARow >= FailuresInARow)
                    {
                        break;
                    }
                }
#pragma warning restore CA1031
            }

            int deleted = await changes.RunAsync([], async change =>
            {
                await change.Database.Attachments.Where(file => failed.Contains(file.Id) && file.State == AttachmentState.Deleting)
                    .ExecuteUpdateAsync(set => set.SetProperty(file => file.StateSince, change.Now + RetryAfter), CancellationToken.None)
                    .ConfigureAwait(false);
                return await change.Database.Attachments.Where(file => gone.Contains(file.Id) && file.State == AttachmentState.Deleting)
                    .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            Metrics.AttachmentsDeleted.Add(deleted);
            if (failuresInARow >= FailuresInARow || batch.Count < Batch)
            {
                return;
            }
        }
    }

    [LoggerMessage(EventId = 2039, Level = LogLevel.Warning, Message = "The bytes of file {File} cannot be deleted; trying again later")]
    private static partial void CannotDelete(ILogger logger, Guid file, Exception exception);

    [LoggerMessage(EventId = 2034, Level = LogLevel.Warning, Message = "Files cannot be cleaned up at the moment; trying again later")]
    private static partial void CannotClean(ILogger logger, Exception exception);
}
