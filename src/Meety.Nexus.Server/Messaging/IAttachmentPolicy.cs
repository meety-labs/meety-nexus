namespace Meety.Nexus.Server.Messaging;

/// <summary>Decides which files are accepted: before the bytes arrive, and after, when their kind is known. Limits of size and
/// quota are checked anyway; this is for rules beyond them, such as kinds of files that an installation does not want.</summary>
public interface IAttachmentPolicy
{
    ValueTask<AttachmentVerdict> BeforeAsync(UploadFacts upload, CancellationToken cancellationToken);

    ValueTask<AttachmentVerdict> AfterAsync(StoredFacts stored, CancellationToken cancellationToken);
}

/// <summary>Every kind of file is accepted.</summary>
public sealed class AcceptAllAttachments : IAttachmentPolicy
{
    public ValueTask<AttachmentVerdict> BeforeAsync(UploadFacts upload, CancellationToken cancellationToken) => ValueTask.FromResult(AttachmentVerdict.Accept);

    public ValueTask<AttachmentVerdict> AfterAsync(StoredFacts stored, CancellationToken cancellationToken) => ValueTask.FromResult(AttachmentVerdict.Accept);
}
