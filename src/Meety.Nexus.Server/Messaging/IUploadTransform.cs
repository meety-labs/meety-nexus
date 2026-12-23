namespace Meety.Nexus.Server.Messaging;

/// <summary>May change the bytes of a file on their way to the store, for example to remove the location from a photo. Size,
/// hash and kind are taken from what comes out of it. It may only make a file smaller: the quota was held for what came in.</summary>
public interface IUploadTransform
{
    ValueTask<TransformedUpload> ApplyAsync(Stream upload, UploadFacts facts, CancellationToken cancellationToken);
}

/// <param name="Content">What is stored.</param>
/// <param name="LocationRemoved">The file is a picture whose location was removed, or that had none.</param>
public sealed record TransformedUpload(Stream Content, bool LocationRemoved);

/// <summary>Files are kept as they were uploaded.</summary>
public sealed class KeepAsUploaded : IUploadTransform
{
    public ValueTask<TransformedUpload> ApplyAsync(Stream upload, UploadFacts facts, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new TransformedUpload(upload, false));
}
