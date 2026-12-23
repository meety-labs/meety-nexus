using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Administration;

/// <param name="NewUsersRemovePhotoLocation">New accounts begin with the location removed from their photos. Existing accounts
/// keep their own choice.</param>
public sealed record InstallationDefaultsInfo(bool NewUsersRemovePhotoLocation);

/// <summary>What administrators decide for the whole installation: the only row of <see cref="InstallationSettings"/>.</summary>
public sealed class InstallationDefaults(Changes changes, IDbContextFactory<NexusDbContext> contexts)
{
    public async Task<InstallationDefaultsInfo> GetAsync(CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return new InstallationDefaultsInfo(await database.NewUsersRemovePhotoLocationAsync().ConfigureAwait(false));
        }
    }

    /// <summary>Records a change only if something changes.</summary>
    public Task<InstallationDefaultsInfo> ChangeAsync(Actor actor, InstallationDefaultsInfo wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return changes.RunAsync([], async change =>
        {
            InstallationSettings? row = await change.Database.InstallationSettings
                .SingleOrDefaultAsync(settings => settings.Id == InstallationSettings.OnlyId, CancellationToken.None).ConfigureAwait(false);
            if (row is null)
            {
                row = new InstallationSettings();
                change.Database.InstallationSettings.Add(row);
            }

            if (row.NewUsersRemovePhotoLocation != wanted.NewUsersRemovePhotoLocation || change.Database.Entry(row).State is EntityState.Added)
            {
                row.NewUsersRemovePhotoLocation = wanted.NewUsersRemovePhotoLocation;
                await change.RecordAsync(actor, AuditAction.ChangeSettings).ConfigureAwait(false);
            }

            return wanted;
        }, cancellationToken);
    }
}
