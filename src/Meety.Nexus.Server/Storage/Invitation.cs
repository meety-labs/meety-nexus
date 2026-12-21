namespace Meety.Nexus.Server.Storage;

/// <summary>Lets one person create an account. An administrator makes it; using it, withdrawing it or its end keeps the row
/// until housekeeping deletes it, so administrators see what became of it.</summary>
public sealed class Invitation
{
    public const int MaxNoteLength = 64;

    public required Guid Id { get; init; }

    /// <summary>SHA-256 of the code in its plain form, without hyphens.</summary>
    public required byte[] CodeHash { get; init; }

    /// <summary>Where it was sent; <c>null</c> if the administrator passes it on themselves. The new account gets this address.</summary>
    public string? Email { get; init; }

    /// <summary>For administrators only: whom it is for.</summary>
    public string? Note { get; init; }

    /// <summary>Missing for the command line on the server.</summary>
    public Guid? AdministratorId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>The account that was made with it; <c>null</c> after the account was deleted.</summary>
    public Guid? UserId { get; set; }

    public DateTimeOffset? WithdrawnAt { get; set; }
}
