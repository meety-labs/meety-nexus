using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Files;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Messaging;

/// <param name="Checked">Files whose bytes were looked for.</param>
/// <param name="Lost">Of them, ready files whose bytes are missing or of another size.</param>
/// <param name="Found">Of them, lost files whose bytes are there again.</param>
public sealed record VerifyOutcome(int Checked, int Lost, int Found);

/// <param name="Listed">Objects in the store.</param>
/// <param name="Orphans">Objects without a row, older than the grace period.</param>
/// <param name="Moved">Of them, set aside.</param>
/// <param name="Tripped">There were too many to set aside without asking: nothing was moved.</param>
public sealed record SweepOutcome(int Listed, int Orphans, int Moved, bool Tripped);

/// <param name="PausedSince">The sweep waits for an administrator since then: after a restore, or since the breaker tripped.</param>
/// <param name="SweptAt">The last sweep that was not a dry run.</param>
/// <param name="Last">What it found and did.</param>
public sealed record SweepRecord(DateTimeOffset? PausedSince, DateTimeOffset? SweptAt, SweepOutcome? Last);

/// <summary>Keeps the file store and the database in step beyond the deletions of housekeeping. <b>Verification</b> asks the store
/// for the bytes of each file in turn: missing bytes make a file lost, bytes that are back make it ready again. The <b>sweep</b>
/// lists the store and sets aside objects that have no row, for example after a restore of an older database; they can be put
/// back for <see cref="AttachmentOptions.QuarantineDays"/>. A sweep that would set aside many objects at once trips a breaker,
/// moves nothing and waits for an administrator, because then the database is more likely to be the wrong one.</summary>
public sealed partial class FileChecks(
    AttachmentStore store, Changes changes, FileStates states, IOptions<AttachmentOptions> options, TimeProvider time, ILogger<FileChecks> logger)
    : IDisposable
{
    /// <summary>The breaker: more objects than this, or more than <see cref="BreakerPercent"/> of the store.</summary>
    public const int BreakerObjects = 1_000;

    public const int BreakerPercent = 5;

    /// <summary>Up to this many objects never trip the percentage, so that a small store is swept.</summary>
    public const int BreakerFloor = 20;

    private const int Batch = 200;

    /// <summary>Objects without a file kept in memory in one sweep at most; beyond, they are only counted. A forced sweep moves
    /// these, and the next one the rest.</summary>
    internal const int MaxKept = 10_000;

    private readonly SemaphoreSlim _running = new(1, 1);

    private AttachmentOptions Settings => options.Value;

    /// <summary>How many files a round of verification every hour checks, so that every file is checked within
    /// <see cref="AttachmentOptions.VerifyDays"/>.</summary>
    public async Task<int> HourlyShareAsync(CancellationToken cancellationToken)
    {
        int files = await changes.RunAsync([], change => change.Database.Attachments
            .CountAsync(file => file.State == AttachmentState.Ready || file.State == AttachmentState.Lost, CancellationToken.None), cancellationToken)
            .ConfigureAwait(false);
        return Math.Max(Batch, (int)Math.Ceiling(files / (Settings.VerifyDays * 24.0)));
    }

    /// <summary>Checks the files that were checked longest ago, or never.</summary>
    /// <param name="limit">At most so many; <c>null</c>: all of them.</param>
    /// <param name="lostOnly">Only lost files: after objects were put back.</param>
    /// <param name="cancellationToken">Stops between files; what was checked stays checked.</param>
    /// <param name="progress">Told how many files were checked so far.</param>
    /// <exception cref="InvalidOperationException">The store cannot be used.</exception>
    public async Task<VerifyOutcome> VerifyAsync(int? limit, bool lostOnly, CancellationToken cancellationToken, IProgress<int>? progress = null)
    {
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureAvailable();
            // Each file once: those checked in this run are newer than its start.
            DateTimeOffset start = time.GetUtcNow();
            (int checkedFiles, int lost, int found) = (0, 0, 0);
            while (limit is null || checkedFiles < limit)
            {
                int take = limit is { } most ? Math.Min(Batch, most - checkedFiles) : Batch;
                List<Attachment> files = await changes.RunAsync([], change => change.Database.Attachments
                    .Where(file => (file.State == AttachmentState.Lost || (!lostOnly && file.State == AttachmentState.Ready))
                        && (file.VerifiedAt == null || file.VerifiedAt < start))
                    .OrderBy(file => file.VerifiedAt != null).ThenBy(file => file.VerifiedAt)
                    .Take(take)
                    .AsNoTracking()
                    .ToListAsync(CancellationToken.None), cancellationToken).ConfigureAwait(false);
                if (files.Count == 0)
                {
                    break;
                }

                List<Guid> confirmed = [];
                foreach (Attachment file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool whole = await store.Files.SizeOfAsync(file.StorageKey, cancellationToken).ConfigureAwait(false) == file.Size;
                    if (whole && file.State == AttachmentState.Lost)
                    {
                        found += await states.MarkFoundAsync(file, cancellationToken).ConfigureAwait(false) ? 1 : 0;
                    }
                    else if (!whole && file.State == AttachmentState.Ready)
                    {
                        lost += await states.MarkLostAsync(file, cancellationToken).ConfigureAwait(false) ? 1 : 0;
                    }

                    // Lost ones count as checked, too, so that the others get their turn.
                    confirmed.Add(file.Id);
                }

                await changes.RunAsync([], change => change.Database.Attachments
                    .Where(file => confirmed.Contains(file.Id) && (file.State == AttachmentState.Ready || file.State == AttachmentState.Lost))
                    .ExecuteUpdateAsync(set => set.SetProperty(file => file.VerifiedAt, change.Now), CancellationToken.None), cancellationToken)
                    .ConfigureAwait(false);
                checkedFiles += files.Count;
                progress?.Report(checkedFiles);
                if (files.Count < take)
                {
                    break;
                }
            }

            return new VerifyOutcome(checkedFiles, lost, found);
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>Lists the store and sets aside the objects without rows that are older than the grace period.</summary>
    /// <param name="dryRun">Only counts; nothing is moved or recorded.</param>
    /// <param name="force">Moves them also when the breaker trips: after an administrator has looked.</param>
    /// <param name="scheduled">By housekeeping: not while the sweep waits for an administrator, and a tripped breaker makes it
    /// wait. A sweep by an administrator that finishes ends the waiting.</param>
    /// <param name="cancellationToken">Stops between objects.</param>
    /// <param name="progress">Told how many objects were listed, then how many were moved.</param>
    /// <returns><c>null</c> if it waits for an administrator.</returns>
    /// <exception cref="InvalidOperationException">The store cannot be used.</exception>
    public async Task<SweepOutcome?> SweepAsync(
        bool dryRun, bool force, bool scheduled, CancellationToken cancellationToken, IProgress<int>? progress = null)
    {
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureAvailable();
            if (scheduled && (await ReadSweepAsync(cancellationToken).ConfigureAwait(false)).PausedSince is not null)
            {
                return null;
            }

            (int listed, int orphans, List<string> kept) = await FindOrphansAsync(cancellationToken).ConfigureAwait(false);
            progress?.Report(listed);
            bool tripped = orphans > BreakerObjects || (orphans > BreakerFloor && orphans * 100L > listed * (long)BreakerPercent);
            int moved = 0;
            if (!dryRun && (!tripped || force))
            {
                // Listing a large store takes long: an object that got its record meanwhile stays.
                foreach (string key in await WithoutRowsAsync(kept, cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await store.Files.QuarantineAsync(key, cancellationToken).ConfigureAwait(false);
                    moved++;
                    progress?.Report(moved);
                }

                Metrics.AttachmentsQuarantined.Add(moved);
            }

            SweepOutcome outcome = new(listed, orphans, moved, tripped && !force);
            if (!dryRun)
            {
                await RecordAsync(outcome, scheduled, cancellationToken).ConfigureAwait(false);
                if (outcome.Tripped)
                {
                    Tripped(logger, orphans, listed);
                }
                else if (moved > 0)
                {
                    SetAside(logger, moved);
                }
            }

            return outcome;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>Deletes what was set aside longer ago than <see cref="AttachmentOptions.QuarantineDays"/>.</summary>
    public Task<int> EmptyExpiredQuarantineAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        store.Files.EmptyQuarantineAsync(now.AddDays(-Settings.QuarantineDays), cancellationToken);

    public Task<SweepRecord> ReadSweepAsync(CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        FileSweep? row = await change.Database.FileSweeps.AsNoTracking().FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
        return row is null
            ? new SweepRecord(null, null, null)
            : new SweepRecord(row.PausedSince, row.SweptAt, row.SweptAt is null ? null : new SweepOutcome(row.Listed, row.Orphans, row.Moved, row.Tripped));
    }, cancellationToken);

    /// <summary>In the change of a restore cleanup: the sweep waits until an administrator runs it, after a dry run.</summary>
    public static async Task PauseSweepAsync(Change change)
    {
        ArgumentNullException.ThrowIfNull(change);
        FileSweep row = await OnlyRowAsync(change).ConfigureAwait(false);
        row.PausedSince ??= change.Now;
    }

    public void Dispose() => _running.Dispose();

    private void EnsureAvailable()
    {
        if (!store.Available)
        {
            throw new InvalidOperationException(store.Problem ?? "Files are switched off.");
        }
    }

    /// <returns>All counted, at most <see cref="MaxKept"/> of the orphans named.</returns>
    private async Task<(int Listed, int Orphans, List<string> Kept)> FindOrphansAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset before = time.GetUtcNow() - TimeSpan.FromHours(Settings.GraceHours);
        int listed = 0;
        int orphans = 0;
        List<string> kept = [];
        List<string> page = [];
        async Task TakeAsync()
        {
            foreach (string key in await WithoutRowsAsync(page, cancellationToken).ConfigureAwait(false))
            {
                orphans++;
                if (kept.Count < MaxKept)
                {
                    kept.Add(key);
                }
            }

            page.Clear();
        }

        await foreach (StoredObject stored in store.Files.ListAsync(cancellationToken).ConfigureAwait(false))
        {
            listed++;
            if (stored.WrittenAt < before)
            {
                page.Add(stored.Key);
            }

            if (page.Count == Batch)
            {
                await TakeAsync().ConfigureAwait(false);
            }
        }

        await TakeAsync().ConfigureAwait(false);
        return (listed, orphans, kept);
    }

    private async Task<IEnumerable<string>> WithoutRowsAsync(List<string> page, CancellationToken cancellationToken)
    {
        if (page.Count == 0)
        {
            return [];
        }

        string[] keys = [.. page];
        HashSet<string> known = await changes.RunAsync([], async change => (await change.Database.Attachments
            .Where(file => keys.Contains(file.StorageKey)).Select(file => file.StorageKey)
            .ToListAsync(CancellationToken.None).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
        return keys.Where(key => !known.Contains(key));
    }

    private Task<bool> RecordAsync(SweepOutcome outcome, bool scheduled, CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        FileSweep row = await OnlyRowAsync(change).ConfigureAwait(false);
        (row.SweptAt, row.Listed, row.Orphans, row.Moved, row.Tripped) = (change.Now, outcome.Listed, outcome.Orphans, outcome.Moved, outcome.Tripped);
        if (outcome.Tripped)
        {
            row.PausedSince ??= change.Now;
        }
        else if (!scheduled)
        {
            row.PausedSince = null;
        }

        return true;
    }, cancellationToken);

    /// <summary>The row is there from the migration on; locked, so that a sweep and a restore cleanup take turns.</summary>
    private static Task<FileSweep> OnlyRowAsync(Change change) => change.Database.FileSweeps
        .FromSql($"SELECT * FROM file_sweep WHERE id = {FileSweep.OnlyId} FOR UPDATE")
        .SingleAsync(CancellationToken.None);

    [LoggerMessage(EventId = 2036, Level = LogLevel.Warning,
        Message = "The sweep of the file store stopped: {Orphans} of {Listed} objects have no record. Nothing was moved; an administrator decides")]
    private static partial void Tripped(ILogger logger, int orphans, int listed);

    [LoggerMessage(EventId = 2037, Level = LogLevel.Information, Message = "{Moved} objects without records were set aside in the file store")]
    private static partial void SetAside(ILogger logger, int moved);
}
