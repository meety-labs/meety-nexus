using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Files;

/// <summary>Objects as files in a folder, spread over subfolders by their keys. A write goes to <c>tmp/</c> on the same volume
/// first and is renamed into place when it is complete and flushed, so a crash leaves no part of a file under a key.</summary>
public sealed class FolderFileStore(IOptions<FileStoreOptions> options, TimeProvider time) : IFileStore
{
    private const string MarkerName = "nexus-store.json";
    private const string TemporaryFolder = "tmp";

    /// <summary>Quarantine: objects set aside under their keys, with the time they were set aside as their time of writing.</summary>
    private const string QuarantineFolder = "trash";
    private const int BufferSize = 81_920;

    /// <summary>Writes that were cut off longer ago than this are removed.</summary>
    private static readonly TimeSpan CutOff = TimeSpan.FromHours(1);

    private string Root => options.Value.Folder;

    public async Task<Guid?> ReadMarkerAsync(CancellationToken cancellationToken)
    {
        string path = Path.Combine(Root, MarkerName);
        if (!File.Exists(path))
        {
            return null;
        }

        await using FileStream marker = File.OpenRead(path);
        return (await JsonSerializer.DeserializeAsync<Marker>(marker, cancellationToken: cancellationToken).ConfigureAwait(false))?.Installation;
    }

    public async Task WriteMarkerAsync(Guid installation, CancellationToken cancellationToken)
    {
        using MemoryStream content = new(JsonSerializer.SerializeToUtf8Bytes(new Marker(installation)));
        await WriteFileAsync(Path.Combine(Root, MarkerName), content, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(Root))
        {
            return Task.FromResult(true);
        }

        bool empty = !Directory.EnumerateDirectories(Root)
            .Where(folder => Path.GetFileName(folder) is not (TemporaryFolder or QuarantineFolder))
            .Any(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any());
        return Task.FromResult(empty);
    }

    public bool HasRoomFor(long bytes)
    {
        DriveInfo drive = new(Path.GetFullPath(Root));
        long reserve = Math.Max(options.Value.MinFreeBytes, drive.TotalSize / 100 * options.Value.MinFreePercent);
        return drive.AvailableFreeSpace - bytes >= reserve;
    }

    public Task<long> WriteAsync(string key, Stream content, CancellationToken cancellationToken) =>
        WriteFileAsync(PathOf(key), content, cancellationToken);

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            return Task.FromResult<Stream?>(new FileStream(
                PathOf(key), FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            File.Delete(PathOf(key));
        }
        catch (DirectoryNotFoundException)
        {
            // Never there: deleted as well.
        }

        return Task.CompletedTask;
    }

    public Task RemoveLeftoversAsync(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(Root, TemporaryFolder);
        if (Directory.Exists(folder))
        {
            DateTime before = (time.GetUtcNow() - CutOff).UtcDateTime;
            foreach (FileInfo part in new DirectoryInfo(folder).EnumerateFiles().Where(part => part.LastWriteTimeUtc < before))
            {
                part.Delete();
            }
        }

        return Task.CompletedTask;
    }

    public Task<long?> SizeOfAsync(string key, CancellationToken cancellationToken)
    {
        FileInfo file = new(PathOf(key));
        return Task.FromResult(file.Exists ? file.Length : (long?)null);
    }

    public async IAsyncEnumerable<StoredObject> ListAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Directory.Exists(Root))
        {
            yield break;
        }

        foreach (DirectoryInfo folder in new DirectoryInfo(Root).EnumerateDirectories()
            .Where(folder => folder.Name is not (TemporaryFolder or QuarantineFolder)))
        {
            foreach (FileInfo file in folder.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new StoredObject(Path.GetRelativePath(Root, file.FullName).Replace('\\', '/'), file.Length,
                    new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero));
            }

            await Task.Yield();
        }
    }

    public StoreSpace? Space()
    {
        if (!Directory.Exists(Root))
        {
            return null;
        }

        DriveInfo drive = new(Path.GetFullPath(Root));
        return new StoreSpace(drive.AvailableFreeSpace, drive.TotalSize);
    }

    public Task QuarantineAsync(string key, CancellationToken cancellationToken)
    {
        string from = PathOf(key);
        string to = Path.Combine([Root, QuarantineFolder, .. key.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: true);
        File.SetLastWriteTimeUtc(to, time.GetUtcNow().UtcDateTime);
        return Task.CompletedTask;
    }

    public Task<QuarantineContent> MeasureQuarantineAsync(CancellationToken cancellationToken)
    {
        (int count, long bytes, DateTime? oldest) = (0, 0, null);
        foreach (FileInfo file in Quarantined())
        {
            count++;
            bytes += file.Length;
            oldest = oldest is { } before && before <= file.LastWriteTimeUtc ? before : file.LastWriteTimeUtc;
        }

        return Task.FromResult(new QuarantineContent(count, bytes, oldest is { } at ? new DateTimeOffset(at, TimeSpan.Zero) : null));
    }

    public Task<int> RestoreQuarantineAsync(CancellationToken cancellationToken)
    {
        string trash = Path.Combine(Root, QuarantineFolder);
        int restored = 0;
        foreach (FileInfo file in Quarantined().ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string target = PathOf(Path.GetRelativePath(trash, file.FullName).Replace('\\', '/'));
            if (File.Exists(target))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file.FullName, target, overwrite: false);
            restored++;
        }

        return Task.FromResult(restored);
    }

    public Task<int> EmptyQuarantineAsync(DateTimeOffset setAsideBefore, CancellationToken cancellationToken)
    {
        int deleted = 0;
        foreach (FileInfo file in Quarantined().Where(file => file.LastWriteTimeUtc < setAsideBefore.UtcDateTime).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            file.Delete();
            deleted++;
        }

        return Task.FromResult(deleted);
    }

    private IEnumerable<FileInfo> Quarantined()
    {
        DirectoryInfo trash = new(Path.Combine(Root, QuarantineFolder));
        return trash.Exists ? trash.EnumerateFiles("*", SearchOption.AllDirectories) : [];
    }

    private async Task<long> WriteFileAsync(string target, Stream content, CancellationToken cancellationToken)
    {
        string temporary = Path.Combine(Root, TemporaryFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            long written;
            FileStreamOptions how = new()
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = BufferSize,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
            {
                how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // Nobody else on the machine.
            }

            FileStream file = new(temporary, how);
            await using (file.ConfigureAwait(false))
            {
                await content.CopyToAsync(file, BufferSize, cancellationToken).ConfigureAwait(false);
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
                written = file.Length;
            }

            File.Move(temporary, target, overwrite: false);
            return written;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>Keys are made of letters, digits, dots, dashes and slashes, in at least two parts (so no key is the marker);
    /// no part is empty or only dots.</summary>
    private string PathOf(string key)
    {
        string[] parts = key.Split('/');
        if (parts.Length < 2 || parts[0] is TemporaryFolder or QuarantineFolder || parts.Any(part => part.Length == 0 || part.All(c => c == '.')
            || !part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')))
        {
            throw new ArgumentException("This is not a key of the store.", nameof(key));
        }

        return Path.Combine([Root, .. parts]);
    }

    private sealed record Marker(Guid Installation);
}
