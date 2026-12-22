using System.Security.Cryptography;

namespace Meety.Nexus.Server.Files;

/// <summary>More bytes came than allowed.</summary>
public sealed class TooLargeException(long limit) : IOException($"More than {limit} bytes.")
{
    public long Limit { get; } = limit;
}

/// <summary>Reads another stream and learns on the way what was read: how many bytes, their SHA-256, and the first bytes,
/// enough to tell the kind of a file. Stops with <see cref="TooLargeException"/> as soon as more than the limit has come, so
/// that a large upload is refused without being stored first.</summary>
public sealed class MeasuredStream(Stream inner, long limit, int headLength = MeasuredStream.DefaultHeadLength) : Stream
{
    /// <summary>Enough for the size of most pictures, also behind large metadata.</summary>
    public const int DefaultHeadLength = 128 * 1024;

    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly byte[] _head = new byte[headLength];
    private byte[]? _sha256;

    public long Count { get; private set; }

    /// <summary>The first bytes, up to the head length.</summary>
    public ReadOnlySpan<byte> Head => _head.AsSpan(0, (int)Math.Min(Count, _head.Length));

    /// <summary>Of everything read; only once the end has been reached.</summary>
    public byte[] Sha256 => _sha256 ?? throw new InvalidOperationException("The end has not been read yet.");

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => Count; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Note(buffer.AsSpan(offset, inner.Read(buffer, offset, count)));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return Note(buffer.Span[..read]);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Note(ReadOnlySpan<byte> read)
    {
        if (read.IsEmpty)
        {
            _sha256 ??= _hash.GetHashAndReset();
            return 0;
        }

        if (Count + read.Length > limit)
        {
            throw new TooLargeException(limit);
        }

        if (Count < _head.Length)
        {
            read[..(int)Math.Min(read.Length, _head.Length - Count)].CopyTo(_head.AsSpan((int)Count));
        }

        _hash.AppendData(read);
        Count += read.Length;
        return read.Length;
    }
}
