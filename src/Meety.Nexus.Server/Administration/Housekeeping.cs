using System.ComponentModel.DataAnnotations;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Administration;

/// <summary>Settings under <c>Nexus:Audit</c>.</summary>
public sealed class AuditOptions
{
    public const string SectionName = "Nexus:Audit";

    /// <summary>How long audit records are kept.</summary>
    [Range(1, 3650)]
    public int KeepDays { get; set; } = 365;
}

/// <summary>Once an hour: deletes sessions that have ended, codes that are too old, invitations that ended long ago, and old audit records.</summary>
public sealed partial class Housekeeping(
    Changes changes, AdminSessions sessions, DatabaseOwner owner, IOptions<AuditOptions> options, ILogger<Housekeeping> logger) : BackgroundService
{
    private static readonly TimeSpan Round = TimeSpan.FromHours(1);

    internal async Task CleanAsync(CancellationToken cancellationToken)
    {
        await sessions.DeleteEndedAsync(cancellationToken).ConfigureAwait(false);
        await changes.RunAsync([], async change =>
        {
            DateTimeOffset old = change.Now - TimeSpan.FromDays(options.Value.KeepDays);
            await change.Database.AuditRecords.Where(record => record.At < old).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await change.Database.EmailCodes.Where(code => code.ExpiresAt <= change.Now).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await Invitations.DeleteOldAsync(change).ConfigureAwait(false);
            return await change.Database.Administrators.Where(row => row.SetupExpiresAt <= change.Now).ExecuteUpdateAsync(
                set => set.SetProperty(row => row.SetupCodeHash, (byte[]?)null).SetProperty(row => row.SetupExpiresAt, (DateTimeOffset?)null),
                CancellationToken.None).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Round);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
#pragma warning disable CA1031 // A database that is away must not end the timer.
                try
                {
                    if (owner.Current is not null)
                    {
                        await CleanAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    CannotClean(logger, exception);
                }
#pragma warning restore CA1031
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    [LoggerMessage(EventId = 2211, Level = LogLevel.Warning, Message = "Old sessions and audit records cannot be deleted at the moment; trying again later")]
    private static partial void CannotClean(ILogger logger, Exception exception);
}
