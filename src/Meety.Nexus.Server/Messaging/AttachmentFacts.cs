namespace Meety.Nexus.Server.Messaging;

/// <summary>What is known of an upload before its bytes arrive.</summary>
/// <param name="Uploader">Who uploads it.</param>
/// <param name="Conversation">Where to.</param>
/// <param name="Name">The cleaned name.</param>
/// <param name="DeclaredType">What the client says it is; not to be trusted.</param>
/// <param name="DeclaredSize">What the client says its size is, if it says.</param>
/// <param name="RemoveLocation">The uploader wants the location removed from photos.</param>
public sealed record UploadFacts(Guid Uploader, Guid Conversation, string Name, string? DeclaredType, long? DeclaredSize, bool RemoveLocation = false);

/// <summary>What is known of a file once its bytes are stored.</summary>
/// <param name="Upload">What was known before.</param>
/// <param name="ContentType">Found from the bytes.</param>
/// <param name="Size">Stored.</param>
public sealed record StoredFacts(UploadFacts Upload, string ContentType, long Size);

/// <summary>Accepted, or refused with a reason that the user is shown.</summary>
public readonly record struct AttachmentVerdict(string? Refusal)
{
    public static AttachmentVerdict Accept => default;

    public bool Accepted => Refusal is null;

    public static AttachmentVerdict Refuse(string reason) => new(reason);
}
