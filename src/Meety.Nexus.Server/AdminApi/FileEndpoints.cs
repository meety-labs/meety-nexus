using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Messaging;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>The files in messages: how many and how large, the state of the store, and the checks that keep it in step with the
/// database. Never names or content of files.</summary>
public static class FileEndpoints
{
    /// <param name="LostOnly">Only the lost files, for example after objects were put back.</param>
    public sealed record VerifyRequest(bool LostOnly);

    /// <param name="DryRun">Only count.</param>
    /// <param name="Force">Set them aside also when there are many. Look at a dry run first.</param>
    public sealed record SweepRequest(bool DryRun, bool Force);

    /// <param name="Deleted">Objects deleted.</param>
    public sealed record EmptiedAnswer(int Deleted);

    internal static void MapFileEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder files = api.MapGroup("/files");
        files.MapGet(string.Empty, async (FileMaintenance maintenance, CancellationToken cancellationToken) =>
                TypedResults.Ok(await maintenance.StatusAsync(cancellationToken).ConfigureAwait(false)))
            .WithName("Files").WithSummary("Files in messages and their store")
            .WithDescription("Counts and bytes by state, the room of the store, what is set aside, the last sweep, and the users with the most bytes.");
        files.MapPost("/verify", async (VerifyRequest request, FileMaintenance maintenance, HttpContext context) =>
                Begun(await maintenance.VerifyAsync(context.Actor(), request.LostOnly, context.RequestAborted).ConfigureAwait(false)))
            .WithName("VerifyFiles").WithSummary("Begin to check the files in the store")
            .WithDescription("Missing bytes make a file lost; bytes that are back make a lost file ready again. Every file is also checked by "
                + "itself within `VerifyDays`. The answer is the job: follow it at `Location` until it is no longer `running`; `processed` "
                + "counts the files checked, `verify` is the outcome.")
            .Produces<JobInfo>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        files.MapPost("/sweep", async (SweepRequest request, FileMaintenance maintenance, HttpContext context) =>
                Begun(await maintenance.SweepAsync(context.Actor(), request.DryRun, request.Force, context.RequestAborted).ConfigureAwait(false)))
            .WithName("SweepFiles").WithSummary("Begin to set aside the objects that no file has")
            .WithDescription("Objects older than `GraceHours` without a record are set aside, to be put back or deleted after `QuarantineDays`. "
                + "If there are more than 1,000, or more than 5% of the store, nothing moves (`tripped`) without `force`. An object that got "
                + "its record while the store was listed stays. A sweep that finishes lets the daily sweep run again after a restore or a "
                + "tripped breaker. Needs a confirmation, unless it is a dry run. The answer is the job, as for a check; `sweep` is the "
                + "outcome.")
            .Produces<JobInfo>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        files.MapPost("/quarantine/restore", async (FileMaintenance maintenance, HttpContext context) =>
                Answer(await maintenance.RestoreQuarantineAsync(context.Actor(), context.RequestAborted).ConfigureAwait(false)))
            .WithName("RestoreFiles").WithSummary("Put back what is set aside")
            .WithDescription("Lost files among it are ready again. Objects that still have no record are set aside again by a sweep after `GraceHours`.")
            .Produces<RestoredFiles>().ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        files.MapPost("/quarantine/empty", EmptyAsync)
            .WithName("EmptyQuarantine").WithSummary("Delete what is set aside, now")
            .WithDescription("Otherwise it goes after `QuarantineDays`. Needs a confirmation.")
            .Produces<EmptiedAnswer>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> EmptyAsync(FileMaintenance maintenance, HttpContext context) =>
        await maintenance.EmptyQuarantineAsync(context.Actor(), context.RequestAborted).ConfigureAwait(false) is { } deleted
            ? TypedResults.Ok(new EmptiedAnswer(deleted))
            : Unavailable();

    private static IResult Answer<T>(T? outcome) where T : class => outcome is null ? Unavailable() : TypedResults.Ok(outcome);

    private static IResult Begun((JobInfo Job, bool Started)? begun) => begun switch
    {
        null => Unavailable(),
        ({ } job, true) => TypedResults.Accepted(JobEndpoints.Address(job), job),
        ({ } job, false) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: Problems.JobRunning,
            title: "One runs already.", extensions: new Dictionary<string, object?> { ["job"] = job }),
    };

    private static ProblemHttpResult Unavailable() =>
        Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.FilesUnavailable, "The file store cannot be used. See its problem in the status.");
}
