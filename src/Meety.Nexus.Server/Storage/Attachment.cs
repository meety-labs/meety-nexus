namespace Meety.Nexus.Server.Storage;

/// <summary>Where the bytes of an attachment are in their life. Stored as words.</summary>
public enum AttachmentState
{
    /// <summary>The row exists; the bytes are on their way to the file store, or were cut off.</summary>
    Uploading,

    /// <summary>The bytes are in the file store, complete.</summary>
    Ready,

    /// <summary>The bytes are to be removed from the file store; then the row goes.</summary>
    Deleting,

    /// <summary>The file store does not have the bytes any more. The row stays, so the file can be shown as lost.</summary>
    Lost,
}

/// <summary>A file in a conversation: what is known about it. The bytes are in the file store under <see cref="StorageKey"/>.
/// The row is written before the bytes and deleted after them, so every object in the store has a row. Its references are
/// set to null when what they point at is deleted, never deleted with it: a row without its message or conversation is
/// found by housekeeping, which deletes the bytes and then the row.</summary>
public sealed class Attachment
{
    public const int MaxNameLength = 255;
    public const int MaxContentTypeLength = 127;
    public const int MaxStorageKeyLength = 64;

    public required Guid Id { get; init; }

    /// <summary>Null once the conversation is deleted.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>Null until it is sent, and again once its message is deleted.</summary>
    public Guid? MessageId { get; set; }

    /// <summary>Null once the account is deleted.</summary>
    public Guid? UploaderId { get; set; }

    public AttachmentState State { get; set; }

    /// <summary>When it came into its present state; while deleting after a failed attempt, when it is tried again.</summary>
    public required DateTimeOffset StateSince { get; set; }

    /// <summary>The cleaned name, shown to members only. Never in keys or logs.</summary>
    public required string Name { get; init; }

    /// <summary>Found from the bytes for known kinds; otherwise <c>application/octet-stream</c>.</summary>
    public required string ContentType { get; set; }

    /// <summary>Of the file as uploaded. While uploading: the size announced, or the largest allowed, for the quota.</summary>
    public long Size { get; set; }

    /// <summary>Of the file as uploaded; null while uploading.</summary>
    public byte[]? Sha256 { get; set; }

    /// <summary>Of images whose size could be read.</summary>
    public int? Width { get; set; }

    public int? Height { get; set; }

    public required string StorageKey { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it was sent with a message; tells "never sent" from "its message is gone".</summary>
    public DateTimeOffset? AttachedAt { get; set; }

    /// <summary>When verification last asked the file store for the bytes: confirmed for a ready file, still missing for a lost
    /// one.</summary>
    public DateTimeOffset? VerifiedAt { get; set; }

    /// <summary>Of the key that encrypts the file in the store; null when it is stored as uploaded.</summary>
    public string? KeyId { get; set; }

    /// <summary>The key of the file, encrypted with the key named by <see cref="KeyId"/>.</summary>
    public byte[]? WrappedKey { get; set; }
}

/// <summary>The only row of its table: the installation that this database and its file store belong to. The store keeps the
/// same ID in a marker, so a store and a database that do not belong together are noticed before anything is changed.</summary>
public sealed class FileStoreIdentity
{
    public const short OnlyId = 1;

    public short Id { get; init; } = OnlyId;

    public required Guid Installation { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>The only row of its table: the last sweep of the file store, which looks for objects without rows, and whether
/// sweeping waits for an administrator.</summary>
public sealed class FileSweep
{
    public const short OnlyId = 1;

    public short Id { get; init; } = OnlyId;

    /// <summary>Set after a restore and when the breaker trips: the sweep waits until an administrator runs it.</summary>
    public DateTimeOffset? PausedSince { get; set; }

    public DateTimeOffset? SweptAt { get; set; }

    /// <summary>Objects that the last sweep looked at.</summary>
    public int Listed { get; set; }

    /// <summary>Objects without rows, older than the grace period.</summary>
    public int Orphans { get; set; }

    /// <summary>Of them, set aside.</summary>
    public int Moved { get; set; }

    /// <summary>The breaker tripped: there were too many to set aside without asking.</summary>
    public bool Tripped { get; set; }
}
