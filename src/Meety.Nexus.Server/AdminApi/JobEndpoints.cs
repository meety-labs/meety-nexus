using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Long work that a request has begun, as it stands.</summary>
public static class JobEndpoints
{
    internal static string Address(JobInfo job) => $"/admin/v1/jobs/{job.Id}";

    internal static void MapJobEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/jobs/{id:guid}", (Guid id, AdminJobs jobs) => jobs.Find(id) is { } job
                ? Results.Ok(job)
                : Problems.Create(StatusCodes.Status404NotFound, Problems.JobNotFound, "There is no such job, or it ended over an hour ago."))
            .WithName("Job").WithSummary("A job as it stands")
            .WithDescription($"`running`, `done` or `failed`. The last {AdminJobs.Kept} are kept for an hour; a restart of the server ends a running "
                + "job as `failed`, and forgets the others.")
            .Produces<JobInfo>().ProducesProblem(StatusCodes.Status404NotFound);
}
