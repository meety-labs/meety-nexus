using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Storage;

/// <summary>The only row of its table: what administrators decide for the whole installation in Nexus Admin.</summary>
public sealed class InstallationSettings
{
    public const short OnlyId = 1;

    public short Id { get; init; } = OnlyId;

    /// <summary>What new users get as <see cref="User.RemovesPhotoLocation"/>. Changing it changes no existing account.</summary>
    public bool NewUsersRemovePhotoLocation { get; set; } = true;
}

internal static class InstallationSettingsQueries
{
    /// <summary>For a new account, in the change that creates it.</summary>
    public static async Task<bool> NewUsersRemovePhotoLocationAsync(this NexusDbContext database) =>
        await database.InstallationSettings.Select(settings => (bool?)settings.NewUsersRemovePhotoLocation)
            .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false) ?? true;
}
