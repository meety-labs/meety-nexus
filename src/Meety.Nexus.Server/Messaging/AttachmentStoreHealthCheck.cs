using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Ready but degraded while files are switched on and their store cannot be used: messages work, files do not.</summary>
public sealed class AttachmentStoreHealthCheck(AttachmentStore store) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(store.Problem is { } problem ? HealthCheckResult.Degraded(problem) : HealthCheckResult.Healthy());
}
