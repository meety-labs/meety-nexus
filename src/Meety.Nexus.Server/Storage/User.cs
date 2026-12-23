namespace Meety.Nexus.Server.Storage;

/// <summary>A person with an account. The row is also the lock for everything that belongs to the
/// person: devices, code, directory, current call and revision (see <see cref="Changes"/>).</summary>
public sealed class User
{
    public const int MaxNameLength = 64;
    public const int MaxEmailLength = 254;

    public required Guid Id { get; init; }

    public required string LoginName { get; set; }

    /// <summary>Login name in the form in which names are compared; unique.</summary>
    public required string LoginKey { get; set; }

    public required string DisplayName { get; set; }

    public bool Disabled { get; set; }

    /// <summary>E-mail address as it was entered. It is here only after it was confirmed, or if an administrator has
    /// set it. Nobody else sees it.</summary>
    public string? Email { get; set; }

    /// <summary>The address in the form in which addresses are compared; unique.</summary>
    public string? EmailKey { get; set; }

    /// <summary>People who saved each other may see that this user is connected.</summary>
    public bool ShowsPresence { get; set; } = true;

    /// <summary>The server removes the location from photos that this user sends. New users get the default of the
    /// installation (<see cref="InstallationSettings"/>).</summary>
    public bool RemovesPhotoLocation { get; set; } = true;

    /// <summary>Devices with push switched on are woken for new messages from others, not only for calls.</summary>
    public bool NotifiesMessages { get; set; } = true;

    /// <summary>The version of the picture (see <see cref="Picture"/>); <c>null</c> if there is none.</summary>
    public string? Picture { get; set; }

    /// <summary>Grows with every change to the calls, settings, devices or directory of this user.</summary>
    public long Revision { get; set; }

    public long SettingsVersion { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the account was deleted. The row stays without anything personal, so that messages and conversations
    /// keep pointing at somebody; queries do not see it unless they ask to (see <see cref="NexusDbContext"/>).</summary>
    public DateTimeOffset? RemovedAt { get; set; }

    /// <summary>How others see a deleted account.</summary>
    public const string RemovedName = "Removed user";

    /// <summary>Stands for the accounts deleted before deleted accounts stayed: their messages lost the author then, and
    /// cannot be told apart any more.</summary>
    public static readonly Guid FormerlyDeleted = new("00000000-0000-0000-0000-00000000d00d");
}
