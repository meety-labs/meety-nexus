namespace Meety.Nexus.Server.Files;

/// <summary>Where the bytes of files live: a folder now, other stores later. Keys are chosen by the caller and contain no
/// user text. Every object is written once and never changed; whoever uses a store keeps a record of each key before
/// writing it, so that nothing in the store is unknown.</summary>
public interface IFileStore
{
    /// <summary>The installation that the store belongs to, or <c>null</c> if it has no marker yet.</summary>
    Task<Guid?> ReadMarkerAsync(CancellationToken cancellationToken);

    /// <summary>Marks the store as belonging to an installation. Only for a store without a marker.</summary>
    Task WriteMarkerAsync(Guid installation, CancellationToken cancellationToken);

    /// <summary>Whether the store holds no objects at all, not counting its marker.</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="bytes"/> more fit without the store running short of room.</summary>
    bool HasRoomFor(long bytes);

    /// <summary>Writes an object whole or not at all: a reader never sees a part of it, also after a crash.</summary>
    /// <returns>The number of bytes written.</returns>
    /// <exception cref="IOException">The key exists already, or the store cannot be written.</exception>
    Task<long> WriteAsync(string key, Stream content, CancellationToken cancellationToken);

    /// <summary>Opens an object for reading; the stream can seek, for ranges.</summary>
    /// <returns><c>null</c> if there is no such object.</returns>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes an object. A missing object counts as deleted.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>Removes the parts of writes that were cut off, for example by a crash.</summary>
    Task RemoveLeftoversAsync(CancellationToken cancellationToken);
}
