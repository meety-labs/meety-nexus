using Meety.Nexus.Server.Files;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Administration;

/// <param name="State">Where the files are in their life.</param>
/// <param name="Count">How many.</param>
/// <param name="Bytes">Together.</param>
public sealed record FileStateCount(AttachmentState State, int Count, long Bytes);

/// <param name="UserId">Whose files.</param>
/// <param name="LoginName">Of the user.</param>
/// <param name="DisplayName">Of the user.</param>
/// <param name="Files">Ready or uploading: what counts towards the quota.</param>
/// <param name="Bytes">Together.</param>
public sealed record FileUser(Guid UserId, string LoginName, string DisplayName, int Files, long Bytes);

/// <param name="MaxFileBytes">The largest file.</param>
/// <param name="QuotaPerUserBytes">All files of one user.</param>
/// <param name="GraceHours">An object without a record is set aside when it is older.</param>
/// <param name="QuarantineDays">What is set aside is deleted after so many days.</param>
/// <param name="VerifyDays">Every file is checked within so many days.</param>
public sealed record FileSettings(long MaxFileBytes, long QuotaPerUserBytes, int GraceHours, int QuarantineDays, int VerifyDays);

/// <param name="Enabled">Files in messages are switched on.</param>
/// <param name="Available">The store can be used: files can be uploaded and downloaded, and the checks run.</param>
/// <param name="Problem">Why the store cannot be used.</param>
/// <param name="Space">Of the store, if it can tell.</param>
/// <param name="States">Files by state; the bytes of uploads are those announced.</param>
/// <param name="Unchecked">Ready and lost files not checked within <c>VerifyDays</c>: they are next.</param>
/// <param name="OldestCheckAt">The file checked longest ago was checked then; <c>null</c> if none was.</param>
/// <param name="Quarantine">What is set aside; <c>null</c> while the store cannot be used.</param>
/// <param name="Sweep">The last sweep, and whether the sweep waits for an administrator.</param>
/// <param name="TopUsers">The 10 users with the most bytes.</param>
/// <param name="Settings">The settings that apply.</param>
public sealed record FileStatus(
    bool Enabled, bool Available, string? Problem, StoreSpace? Space, IReadOnlyList<FileStateCount> States, int Unchecked,
    DateTimeOffset? OldestCheckAt, QuarantineContent? Quarantine, SweepRecord Sweep, IReadOnlyList<FileUser> TopUsers, FileSettings Settings);

/// <summary>What administrators see of the files in messages, and the checks they run by hand. Shows numbers and users, never the
/// names or the content of files. Every action is recorded before it begins, so that nothing happens without its record;
/// sweeping and emptying the quarantine need a password entered recently.</summary>
public sealed class FileMaintenance(
    AttachmentStore store, FileChecks checks, Changes changes, IOptions<AttachmentOptions> options, IDbContextFactory<NexusDbContext> contexts,
    TimeProvider time, AdminJobs jobs)
{
    private const int TopUserCount = 10;

    public async Task<FileStatus> StatusAsync(CancellationToken cancellationToken)
    {
        AttachmentOptions settings = options.Value;
        bool available = await store.ReadyAsync(cancellationToken).ConfigureAwait(false);
        DateTimeOffset due = time.GetUtcNow().AddDays(-settings.VerifyDays);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            List<FileStateCount> states = await database.Attachments.GroupBy(file => file.State)
                .Select(group => new FileStateCount(group.Key, group.Count(), group.Sum(file => file.Size)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            IQueryable<Attachment> kept = database.Attachments.Where(file => file.State == AttachmentState.Ready || file.State == AttachmentState.Lost);
            int notChecked = await kept.CountAsync(file => file.VerifiedAt == null || file.VerifiedAt < due, cancellationToken).ConfigureAwait(false);
            DateTimeOffset? oldest = await kept.MinAsync(file => file.VerifiedAt, cancellationToken).ConfigureAwait(false);
            List<FileUser> users = await database.Attachments
                .Where(file => file.UploaderId != null && (file.State == AttachmentState.Ready || file.State == AttachmentState.Uploading))
                .GroupBy(file => file.UploaderId!.Value)
                .Select(group => new { UserId = group.Key, Files = group.Count(), Bytes = group.Sum(file => file.Size) })
                .OrderByDescending(group => group.Bytes).Take(TopUserCount)
                .Join(database.Users, group => group.UserId, user => user.Id,
                    (group, user) => new FileUser(user.Id, user.LoginName, user.DisplayName, group.Files, group.Bytes))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return new FileStatus(
                settings.Enabled,
                available,
                store.Problem,
                available ? store.Files.Space() : null,
                [.. states.OrderBy(count => count.State)],
                notChecked,
                oldest,
                available ? await store.Files.MeasureQuarantineAsync(cancellationToken).ConfigureAwait(false) : null,
                await checks.ReadSweepAsync(cancellationToken).ConfigureAwait(false),
                [.. users.OrderByDescending(user => user.Bytes)],
                new FileSettings(settings.MaxFileBytes, settings.QuotaPerUserBytes, settings.GraceHours, settings.QuarantineDays, settings.VerifyDays));
        }
    }

    /// <summary>Begins to check every file, or only the lost ones (after objects were put back).</summary>
    /// <returns><c>null</c> if the store cannot be used; <c>Started: false</c> with the check that runs already.</returns>
    public Task<(JobInfo Job, bool Started)?> VerifyAsync(Actor actor, bool lostOnly, CancellationToken cancellationToken) =>
        StartAsync(actor, JobKind.VerifyFiles, AuditAction.VerifyFiles, dangerous: false, async (job, progress, stopping) =>
            job with { Verify = await checks.VerifyAsync(null, lostOnly, stopping, progress).ConfigureAwait(false) },
            job => job.Verify?.Checked, cancellationToken);

    /// <summary>Begins to set aside the objects without records; a dry run only counts them, without a record in the audit.
    /// <paramref name="force"/> moves them also when there are many: after a look at the dry run.</summary>
    /// <returns><c>null</c> if the store cannot be used; <c>Started: false</c> with the sweep that runs already.</returns>
    public Task<(JobInfo Job, bool Started)?> SweepAsync(Actor actor, bool dryRun, bool force, CancellationToken cancellationToken) =>
        StartAsync(actor, JobKind.SweepFiles, dryRun ? null : AuditAction.SweepFiles, dangerous: true, async (job, progress, stopping) =>
            job with
            {
                Sweep = await checks.SweepAsync(dryRun, force, scheduled: false, stopping, progress).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("A sweep by hand never waits."),
            },
            job => job.Sweep?.Moved, cancellationToken);

    /// <param name="actor">Who begins it.</param>
    /// <param name="kind">One of each kind at a time.</param>
    /// <param name="action">Recorded at the start, with the end; <c>null</c>: neither.</param>
    /// <param name="dangerous">The action needs a password entered recently: asked before anything begins.</param>
    /// <param name="work">The job with its result.</param>
    /// <param name="done">How many the job did, for the record of its end.</param>
    /// <param name="cancellationToken">Until it begins; the job runs until it ends or the server stops.</param>
    private async Task<(JobInfo Job, bool Started)?> StartAsync(
        Actor actor, JobKind kind, AuditAction? action, bool dangerous, Func<JobInfo, IProgress<int>, CancellationToken, Task<JobInfo>> work,
        Func<JobInfo, int?> done, CancellationToken cancellationToken)
    {
        if (!await store.ReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        (JobInfo job, bool started) = jobs.Reserve(kind);
        if (!started)
        {
            return (job, false);
        }

        try
        {
            if (action is { } begun)
            {
                await RecordAsync(actor, begun, dangerous).ConfigureAwait(false);
            }
        }
        catch
        {
            jobs.Abandon(job);
            throw;
        }

        jobs.Run(job, (progress, stopping) => work(job, progress, stopping), end => action is null
            ? Task.CompletedTask
            : changes.RunAsync([], change =>
            {
                change.RecordEnd(actor, end.State == JobState.Done ? AuditAction.JobDone : AuditAction.JobFailed, done(end) ?? end.Processed);
                return Task.FromResult(true);
            }, CancellationToken.None));
        return (job, true);
    }

    /// <summary>Puts back everything that is set aside, then checks the lost files, which may be among it.</summary>
    /// <returns><c>null</c> if the store cannot be used.</returns>
    public async Task<RestoredFiles?> RestoreQuarantineAsync(Actor actor, CancellationToken cancellationToken)
    {
        if (!await store.ReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        await RecordAsync(actor, AuditAction.RestoreFiles, dangerous: false).ConfigureAwait(false);
        int restored = await store.Files.RestoreQuarantineAsync(cancellationToken).ConfigureAwait(false);
        VerifyOutcome found = await checks.VerifyAsync(null, lostOnly: true, cancellationToken).ConfigureAwait(false);
        return new RestoredFiles(restored, found.Found);
    }

    /// <summary>Deletes everything that is set aside, now.</summary>
    /// <returns>How many objects were deleted; <c>null</c> if the store cannot be used.</returns>
    public async Task<int?> EmptyQuarantineAsync(Actor actor, CancellationToken cancellationToken)
    {
        if (!await store.ReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        await RecordAsync(actor, AuditAction.EmptyQuarantine, dangerous: true).ConfigureAwait(false);
        return await store.Files.EmptyQuarantineAsync(DateTimeOffset.MaxValue, cancellationToken).ConfigureAwait(false);
    }

    private Task<bool> RecordAsync(Actor actor, AuditAction action, bool dangerous) => changes.RunAsync([], async change =>
    {
        await change.RecordAsync(actor, action, dangerous: dangerous).ConfigureAwait(false);
        return true;
    }, CancellationToken.None);
}

/// <param name="Restored">Objects put back.</param>
/// <param name="Found">Lost files that are ready again.</param>
public sealed record RestoredFiles(int Restored, int Found);
