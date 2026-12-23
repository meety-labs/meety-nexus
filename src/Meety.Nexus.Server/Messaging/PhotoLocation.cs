using System.Buffers.Binary;
using System.Text;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Removes where a photo was taken from JPEG, PNG and WebP, without encoding the picture again: the GPS part of EXIF
/// is blanked where it is, so nothing else moves and orientation stays, and XMP, which may repeat it, goes. Other files, and
/// pictures larger than <see cref="MaxBytes"/>, pass as they are.</summary>
public sealed class PhotoLocation : IUploadTransform
{
    /// <summary>A picture is read whole to be cleaned; phone photos are far smaller.</summary>
    public const int MaxBytes = 64 * 1024 * 1024;

    private const int Head = 16;

    public async ValueTask<TransformedUpload> ApplyAsync(Stream upload, UploadFacts facts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.RemoveLocation)
        {
            return new TransformedUpload(upload, false);
        }

        byte[] head = new byte[Head];
        int read = await upload.ReadAtLeastAsync(head, Head, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        Func<byte[], byte[]?>? clean = KindOf(head.AsSpan(0, read));
        if (clean is null)
        {
            return new TransformedUpload(new PrefixedStream(head.AsMemory(0, read), upload), false);
        }

        using MemoryStream whole = new();
        await whole.WriteAsync(head.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        byte[] buffer = new byte[81920];
        int part;
        while ((part = await upload.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await whole.WriteAsync(buffer.AsMemory(0, part), cancellationToken).ConfigureAwait(false);
            if (whole.Length > MaxBytes)
            {
                // Too large to read whole: the rest follows as it comes.
                return new TransformedUpload(new PrefixedStream(whole.ToArray(), upload), false);
            }
        }

        byte[] bytes = whole.ToArray();
        byte[]? cleaned = clean(bytes);
        return new TransformedUpload(new MemoryStream(cleaned ?? bytes, writable: false), cleaned is not null);
    }

    private static Func<byte[], byte[]?>? KindOf(ReadOnlySpan<byte> head) =>
        head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? Jpeg
        : head.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]) ? Png
        : head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) ? WebP
        : null;

    /// <returns><c>null</c> if the picture cannot be read.</returns>
    internal static byte[]? Jpeg(byte[] bytes)
    {
        using MemoryStream output = new(bytes.Length);
        output.Write(bytes, 0, 2);
        int at = 2;
        while (at + 4 <= bytes.Length)
        {
            if (bytes[at] != 0xFF)
            {
                return null;
            }

            byte marker = bytes[at + 1];
            if (marker == 0xDA || marker == 0xD9)
            {
                // The picture itself: no more metadata before it.
                output.Write(bytes, at, bytes.Length - at);
                return output.ToArray();
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at + 2));
            if (length < 2 || at + 2 + length > bytes.Length)
            {
                return null;
            }

            Span<byte> payload = bytes.AsSpan(at + 4, length - 2);
            if (marker == 0xE1 && (payload.StartsWith(Xmp) || payload.StartsWith(XmpExtension)))
            {
                at += 2 + length;
                continue;
            }

            if (marker == 0xE1 && payload.StartsWith(ExifStart))
            {
                Tiff.ClearGps(payload[ExifStart.Length..]);
            }

            output.Write(bytes, at, 2 + length);
            at += 2 + length;
        }

        return null;
    }

    internal static byte[]? Png(byte[] bytes)
    {
        using MemoryStream output = new(bytes.Length);
        output.Write(bytes, 0, 8);
        int at = 8;
        while (at + 12 <= bytes.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at));
            if (length < 0 || at + 12L + length > bytes.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> type = bytes.AsSpan(at + 4, 4);
            Span<byte> data = bytes.AsSpan(at + 8, length);
            bool end = type.SequenceEqual("IEND"u8);
            if (type.SequenceEqual("iTXt"u8) && data.StartsWith("XML:com.adobe.xmp\0"u8))
            {
                at += 12 + length;
                continue;
            }

            if (type.SequenceEqual("eXIf"u8) && Tiff.ClearGps(data))
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 8 + length), Crc32.Of(bytes.AsSpan(at + 4, 4 + length)));
            }

            output.Write(bytes, at, 12 + length);
            at += 12 + length;
            if (end)
            {
                return output.ToArray();
            }
        }

        return null;
    }

    internal static byte[]? WebP(byte[] bytes)
    {
        using MemoryStream output = new(bytes.Length);
        output.Write(bytes, 0, 12);
        int at = 12;
        while (at + 8 <= bytes.Length)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 4));
            int padded = length + (length & 1);
            if (length < 0 || at + 8L + length > bytes.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> type = bytes.AsSpan(at, 4);
            Span<byte> data = bytes.AsSpan(at + 8, length);
            int next = Math.Min(bytes.Length, at + 8 + padded);
            if (type.SequenceEqual("XMP "u8))
            {
                at = next;
                continue;
            }

            if (type.SequenceEqual("EXIF"u8))
            {
                Tiff.ClearGps(data.StartsWith(ExifStart) ? data[ExifStart.Length..] : data);
            }

            if (type.SequenceEqual("VP8X"u8) && length > 0)
            {
                data[0] &= unchecked((byte)~0x04); // No XMP any more.
            }

            output.Write(bytes, at, next - at);
            at = next;
        }

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        return result;
    }

    private static ReadOnlySpan<byte> ExifStart => "Exif\0\0"u8;

    private static ReadOnlySpan<byte> Xmp => "http://ns.adobe.com/xap/1.0/\0"u8;

    private static ReadOnlySpan<byte> XmpExtension => "http://ns.adobe.com/xmp/extension/\0"u8;

    /// <summary>EXIF is a small TIFF: a header, then lists of entries that point into it.</summary>
    internal static class Tiff
    {
        private const ushort GpsPointer = 0x8825;

        /// <summary>Blanks the GPS list and the values it points to; the pointer then leads to an empty list.</summary>
        /// <returns>Whether there was one.</returns>
        public static bool ClearGps(Span<byte> tiff)
        {
            if (tiff.Length < 8 || !(tiff[..2].SequenceEqual("II"u8) || tiff[..2].SequenceEqual("MM"u8)))
            {
                return false;
            }

            bool little = tiff[0] == (byte)'I';
            uint first = U32(tiff, 4, little);
            if (Entries(tiff, first, little) is not { } entries)
            {
                return false;
            }

            for (int index = 0; index < entries; index++)
            {
                int entry = (int)first + 2 + (index * 12);
                if (U16(tiff, entry, little) == GpsPointer)
                {
                    return ClearList(tiff, U32(tiff, entry + 8, little), little);
                }
            }

            return false;
        }

        private static bool ClearList(Span<byte> tiff, uint list, bool little)
        {
            if (Entries(tiff, list, little) is not { } entries)
            {
                return false;
            }

            for (int index = 0; index < entries; index++)
            {
                int entry = (int)list + 2 + (index * 12);
                long size = TypeSize(U16(tiff, entry + 2, little)) * (long)U32(tiff, entry + 4, little);
                if (size > 4)
                {
                    uint at = U32(tiff, entry + 8, little);
                    if (at + size <= tiff.Length)
                    {
                        tiff.Slice((int)at, (int)size).Clear();
                    }
                }
            }

            tiff.Slice((int)list, 2 + (entries * 12)).Clear();
            return true;
        }

        private static int? Entries(ReadOnlySpan<byte> tiff, uint list, bool little)
        {
            if (list + 2L > tiff.Length)
            {
                return null;
            }

            int entries = U16(tiff, (int)list, little);
            return list + 2L + (entries * 12L) + 4 <= tiff.Length ? entries : null;
        }

        private static int TypeSize(ushort type) => type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            5 or 10 or 12 => 8,
            _ => 1,
        };

        private static ushort U16(ReadOnlySpan<byte> tiff, int at, bool little) =>
            little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[at..]) : BinaryPrimitives.ReadUInt16BigEndian(tiff[at..]);

        private static uint U32(ReadOnlySpan<byte> tiff, int at, bool little) =>
            little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[at..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[at..]);
    }

    /// <summary>The checksum of PNG chunks.</summary>
    internal static class Crc32
    {
        private static readonly uint[] s_table = [.. Enumerable.Range(0, 256).Select(value =>
        {
            uint crc = (uint)value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }

            return crc;
        })];

        public static uint Of(ReadOnlySpan<byte> bytes)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte value in bytes)
            {
                crc = s_table[(crc ^ value) & 0xFF] ^ (crc >> 8);
            }

            return crc ^ 0xFFFFFFFF;
        }
    }

    /// <summary>What was read to look, then the rest.</summary>
    private sealed class PrefixedStream(ReadOnlyMemory<byte> prefix, Stream rest) : Stream
    {
        private ReadOnlyMemory<byte> _prefix = prefix;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_prefix.IsEmpty)
            {
                return await rest.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            int count = Math.Min(buffer.Length, _prefix.Length);
            _prefix[..count].CopyTo(buffer);
            _prefix = _prefix[count..];
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
