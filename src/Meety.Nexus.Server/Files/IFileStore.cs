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

    /// <summary>The size of an object, to check that it is there and whole.</summary>
    /// <returns><c>null</c> if there is no such object.</returns>
    Task<long?> SizeOfAsync(string key, CancellationToken cancellationToken);

    /// <summary>Every object, in no particular order, without the marker, cut-off writes and quarantine.</summary>
    IAsyncEnumerable<StoredObject> ListAsync(CancellationToken cancellationToken);

    /// <summary>How much room the store has, if it can tell.</summary>
    StoreSpace? Space();

    /// <summary>Sets an object aside, under the same key, instead of deleting it: it can be put back.</summary>
    Task QuarantineAsync(string key, CancellationToken cancellationToken);

    /// <summary>What is set aside.</summary>
    Task<QuarantineContent> MeasureQuarantineAsync(CancellationToken cancellationToken);

    /// <summary>Puts back what is set aside, unless an object with its key is there again.</summary>
    /// <returns>How many were put back.</returns>
    Task<int> RestoreQuarantineAsync(CancellationToken cancellationToken);

    /// <summary>Deletes what was set aside before a time.</summary>
    /// <returns>How many were deleted.</returns>
    Task<int> EmptyQuarantineAsync(DateTimeOffset setAsideBefore, CancellationToken cancellationToken);
}

/// <param name="Key">As written.</param>
/// <param name="Size">In bytes.</param>
/// <param name="WrittenAt">By the store's own clock.</param>
public sealed record StoredObject(string Key, long Size, DateTimeOffset WrittenAt);

/// <param name="FreeBytes">What can still be written.</param>
/// <param name="TotalBytes">Of the volume or service.</param>
public sealed record StoreSpace(long FreeBytes, long TotalBytes);

/// <param name="Count">Objects set aside.</param>
/// <param name="Bytes">Together.</param>
/// <param name="OldestAt">When the oldest of them was set aside; <c>null</c> if there are none.</param>
public sealed record QuarantineContent(int Count, long Bytes, DateTimeOffset? OldestAt);
