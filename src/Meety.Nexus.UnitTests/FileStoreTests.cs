using Meety.Nexus.Server.Files;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.UnitTests;

public sealed class FileStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"nexus-store-{Guid.NewGuid():N}");
    private readonly FolderFileStore _store;

    public FileStoreTests() => _store = new FolderFileStore(Options.Create(new FileStoreOptions { Folder = _folder }), TimeProvider.System);

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Object_IsWrittenWhole_ReadAndDeleted()
    {
        Assert.True(await _store.IsEmptyAsync(Cancelled));
        Assert.Equal(5, await _store.WriteAsync("ab/cd/object-1", new MemoryStream([1, 2, 3, 4, 5]), Cancelled));
        Assert.False(await _store.IsEmptyAsync(Cancelled));

        await using (Stream? read = await _store.OpenReadAsync("ab/cd/object-1", Cancelled))
        {
            Assert.NotNull(read);
            Assert.True(read.CanSeek);
            using MemoryStream copy = new();
            await read.CopyToAsync(copy, Cancelled);
            Assert.Equal([1, 2, 3, 4, 5], copy.ToArray());
        }

        await Assert.ThrowsAsync<IOException>(() => _store.WriteAsync("ab/cd/object-1", new MemoryStream([9]), Cancelled)); // Never replaced.
        await _store.DeleteAsync("ab/cd/object-1", Cancelled);
        await _store.DeleteAsync("ab/cd/object-1", Cancelled);
        await _store.DeleteAsync("zz/zz/never", Cancelled);
        Assert.Null(await _store.OpenReadAsync("ab/cd/object-1", Cancelled));
    }

    [Fact]
    public async Task CutOffWrite_LeavesNoObject()
    {
        await Assert.ThrowsAsync<TooLargeException>(() => _store.WriteAsync("ab/cd/big", new MeasuredStream(new MemoryStream(new byte[100]), 10), Cancelled));
        Assert.Null(await _store.OpenReadAsync("ab/cd/big", Cancelled));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("object")]
    [InlineData("tmp/object")]
    [InlineData("ab/../../etc")]
    [InlineData("ab//object")]
    [InlineData("ab/ob ject")]
    [InlineData("/ab/object")]
    public async Task ForeignKeys_AreRefused(string key) =>
        await Assert.ThrowsAsync<ArgumentException>(() => _store.OpenReadAsync(key, Cancelled));

    [Fact]
    public async Task Marker_TellsTheInstallation_AndIsNoObject()
    {
        Assert.Null(await _store.ReadMarkerAsync(Cancelled));
        Guid installation = Guid.NewGuid();
        await _store.WriteMarkerAsync(installation, Cancelled);
        Assert.Equal(installation, await _store.ReadMarkerAsync(Cancelled));
        Assert.True(await _store.IsEmptyAsync(Cancelled));
    }

    [Fact]
    public async Task MeasuredStream_CountsKeepsTheStartAndHashes()
    {
        byte[] bytes = [.. Enumerable.Range(0, 1000).Select(number => (byte)number)];
        await using MeasuredStream measured = new(new MemoryStream(bytes), 1000, headLength: 16);
        Assert.Throws<InvalidOperationException>(() => measured.Sha256);
        await measured.CopyToAsync(Stream.Null, Cancelled);
        Assert.Equal(1000, measured.Count);
        Assert.Equal(bytes[..16], measured.Head.ToArray());
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(bytes), measured.Sha256);
    }
}
