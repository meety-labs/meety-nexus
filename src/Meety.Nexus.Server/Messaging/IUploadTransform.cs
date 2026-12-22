namespace Meety.Nexus.Server.Messaging;

/// <summary>May change the bytes of a file on their way to the store, for example to remove the location from a photo. Size,
/// hash and kind are taken from what comes out of it.</summary>
public interface IUploadTransform
{
    Stream Apply(Stream upload, UploadFacts facts);
}

/// <summary>Files are kept as they were uploaded.</summary>
public sealed class KeepAsUploaded : IUploadTransform
{
    public Stream Apply(Stream upload, UploadFacts facts) => upload;
}
