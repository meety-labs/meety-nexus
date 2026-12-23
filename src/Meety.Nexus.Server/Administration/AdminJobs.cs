using Meety.Nexus.Server.Messaging;

namespace Meety.Nexus.Server.Administration;

public enum JobKind
{
    VerifyFiles,
    SweepFiles,
}

public enum JobState
{
    Running,
    Done,
    Failed,
}

/// <summary>Long work of administrators, as it stands.</summary>
/// <param name="Id">Its address is <c>/admin/v1/jobs/{id}</c>.</param>
/// <param name="Kind">What it does.</param>
/// <param name="State">`running` until it is `done` or has `failed`.</param>
/// <param name="StartedAt">When it began.</param>
/// <param name="EndedAt">When it ended; `null` while it runs.</param>
/// <param name="Processed">Files checked, or objects listed and then moved.</param>
/// <param name="Verify">The outcome of a check of files, once done.</param>
/// <param name="Sweep">The outcome of a sweep, once done.</param>
public sealed record JobInfo(
    Guid Id, JobKind Kind, JobState State, int Processed, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    VerifyOutcome? Verify = null, SweepOutcome? Sweep = null);

/// <summary>
/// Long work of administrators that runs after the request which began it: at most one of each kind at a time, the
/// last <see cref="Kept"/> kept for <see cref="KeptFor"/>. In memory only: one server owns the database, and a restart
/// stops a running job, which then ends as failed.
/// </summary>
public sealed partial class AdminJobs(TimeProvider time, IHostApplicationLifetime lifetime, ILogger<AdminJobs> logger)
{
    public const int Kept = 20;
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private readonly List<JobInfo> _jobs = [];

    /// <returns>The job as it is now; <c>null</c> if there is none (any more).</returns>
    public JobInfo? Find(Guid id)
    {
        lock (_lock)
        {
            Forget();
            return _jobs.Find(job => job.Id == id);
        }
    }

    /// <summary>A new running job of the kind, which nothing runs yet.</summary>
    /// <returns><c>Started: false</c> with the one already running.</returns>
    public (JobInfo Job, bool Started) Reserve(JobKind kind)
    {
        lock (_lock)
        {
            Forget();
            if (_jobs.Find(job => job.Kind == kind && job.State == JobState.Running) is { } running)
            {
                return (running, false);
            }

            JobInfo job = new(Guid.CreateVersion7(), kind, JobState.Running, 0, time.GetUtcNow(), null);
            _jobs.Add(job);
            return (job, true);
        }
    }

    /// <summary>A reserved job that may not begin after all.</summary>
    public void Abandon(JobInfo job)
    {
        lock (_lock)
        {
            _jobs.RemoveAll(known => known.Id == job.Id);
        }
    }

    /// <summary>Runs the reserved job in the background until it ends or the server stops.</summary>
    /// <param name="job">From <see cref="Reserve"/>.</param>
    /// <param name="work">Its result, as the job has it when done.</param>
    /// <param name="ended">Told of the end, done or failed.</param>
    public void Run(JobInfo job, Func<IProgress<int>, CancellationToken, Task<JobInfo>> work, Func<JobInfo, Task> ended)
    {
        ArgumentNullException.ThrowIfNull(job);
        Progress progress = new(this, job.Id);
        _ = Task.Run(async () =>
        {
            JobInfo end;
            try
            {
                JobInfo result = await work(progress, lifetime.ApplicationStopping).ConfigureAwait(false);
                end = Update(job.Id, now => result with { State = JobState.Done, Processed = now.Processed, EndedAt = time.GetUtcNow() });
            }
            catch (Exception exception)
            {
                Failed(logger, exception, job.Kind);
                end = Update(job.Id, now => now with { State = JobState.Failed, EndedAt = time.GetUtcNow() });
            }

            try
            {
                await ended(end).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Failed(logger, exception, job.Kind);
            }
        }, CancellationToken.None);
    }

    private JobInfo Update(Guid id, Func<JobInfo, JobInfo> change)
    {
        lock (_lock)
        {
            int index = _jobs.FindIndex(job => job.Id == id);
            return _jobs[index] = change(_jobs[index]);
        }
    }

    /// <summary>Ended jobs older than an hour, and the oldest ended ones beyond <see cref="Kept"/>.</summary>
    private void Forget()
    {
        DateTimeOffset before = time.GetUtcNow() - KeptFor;
        _jobs.RemoveAll(job => job.EndedAt < before);
        while (_jobs.Count > Kept && _jobs.FindIndex(job => job.State != JobState.Running) is var oldest and >= 0)
        {
            _jobs.RemoveAt(oldest);
        }
    }

    private sealed class Progress(AdminJobs jobs, Guid id) : IProgress<int>
    {
        public void Report(int value) => jobs.Update(id, job => job with { Processed = value });
    }

    [LoggerMessage(EventId = 2040, Level = LogLevel.Error, Message = "An administrator's job {Kind} failed.")]
    private static partial void Failed(ILogger logger, Exception exception, JobKind kind);
}
