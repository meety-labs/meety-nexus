using System.Buffers.Binary;
using System.Text;
using Meety.Nexus.Server.Messaging;

namespace Meety.Nexus.UnitTests;

public sealed class PhotoLocationTests
{
    private static readonly byte[] s_latitude = [0x59, 0x13, 0x37, 0x42, 0x00, 0x00, 0x00, 0x01];
    private static readonly byte[] s_pixels = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66];
    private static readonly byte[] s_xmp = Encoding.ASCII.GetBytes("<x:xmpmeta><exif:GPSLatitude>59,13</exif:GPSLatitude></x:xmpmeta>");
    private static readonly UploadFacts s_remove = new(Guid.NewGuid(), Guid.NewGuid(), "photo", null, null, RemoveLocation: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Jpeg_LosesGpsAndXmp_AndKeepsOrientationAndPicture(bool little)
    {
        byte[] photo = Jpeg(little);

        (byte[] cleaned, bool removed) = await ApplyAsync(photo, s_remove);

        Assert.True(removed);
        AssertNoLocation(cleaned);
        Assert.Equal(0xFFD8, BinaryPrimitives.ReadUInt16BigEndian(cleaned));
        Assert.True(cleaned.AsSpan().EndsWith((byte[])[0xFF, 0xDA, 0x00, 0x08, .. s_pixels, 0xFF, 0xD9]));
        Assert.Equal(photo.Length - Segment(0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. s_xmp]).Length, cleaned.Length);
        Assert.True(HasOrientation(cleaned, little));
    }

    [Fact]
    public async Task Png_LosesGpsAndXmp_WithValidChecksums()
    {
        (byte[] cleaned, bool removed) = await ApplyAsync(Png(), s_remove);

        Assert.True(removed);
        AssertNoLocation(cleaned);
        int at = 8;
        List<string> chunks = [];
        while (at < cleaned.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(cleaned.AsSpan(at));
            chunks.Add(Encoding.ASCII.GetString(cleaned, at + 4, 4));
            Assert.Equal(PhotoLocation.Crc32.Of(cleaned.AsSpan(at + 4, 4 + length)), BinaryPrimitives.ReadUInt32BigEndian(cleaned.AsSpan(at + 8 + length)));
            at += 12 + length;
        }

        Assert.Equal(["IHDR", "eXIf", "IDAT", "IEND"], chunks);
    }

    [Fact]
    public async Task WebP_LosesGpsAndXmp_WithTheRightSizeAndFlags()
    {
        (byte[] cleaned, bool removed) = await ApplyAsync(WebP(), s_remove);

        Assert.True(removed);
        AssertNoLocation(cleaned);
        Assert.Equal(cleaned.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(cleaned.AsSpan(4)));
        Assert.DoesNotContain("XMP ", Encoding.ASCII.GetString(cleaned), StringComparison.Ordinal);
        Assert.Equal(0x08, cleaned[20]); // VP8X: EXIF stays announced, XMP not.
    }

    [Fact]
    public async Task ChosenNotToRemove_EverythingStays()
    {
        byte[] photo = Jpeg(little: true);

        (byte[] result, bool removed) = await ApplyAsync(photo, s_remove with { RemoveLocation = false });

        Assert.False(removed);
        Assert.Equal(photo, result);
    }

    [Theory]
    [InlineData("%PDF-1.7 a document that is long enough")]
    [InlineData("tiny")]
    [InlineData("")]
    public async Task OtherFiles_PassAsTheyAre(string content)
    {
        byte[] file = Encoding.ASCII.GetBytes(content);

        (byte[] result, bool removed) = await ApplyAsync(file, s_remove);

        Assert.False(removed);
        Assert.Equal(file, result);
    }

    [Fact]
    public async Task BrokenPicture_PassesAsItIs()
    {
        byte[] broken = Jpeg(little: true)[..40];

        (byte[] result, bool removed) = await ApplyAsync(broken, s_remove);

        Assert.False(removed);
        Assert.Equal(broken, result);
    }

    private static async Task<(byte[] Bytes, bool Removed)> ApplyAsync(byte[] upload, UploadFacts facts)
    {
        TransformedUpload transformed = await new PhotoLocation().ApplyAsync(new MemoryStream(upload), facts, CancellationToken.None);
        using MemoryStream output = new();
        await transformed.Content.CopyToAsync(output);
        return (output.ToArray(), transformed.LocationRemoved);
    }

    private static void AssertNoLocation(byte[] cleaned)
    {
        Assert.Equal(-1, cleaned.AsSpan().IndexOf(s_latitude));
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("GPSLatitude"u8));
    }

    /// <summary>IFD0 with the orientation and the GPS pointer; the GPS list with a latitude reference and one rational.</summary>
    private static byte[] Exif(bool little)
    {
        TiffWriter tiff = new(new byte[8 + 2 + (2 * 12) + 4 + 2 + (2 * 12) + 4 + 8], little);
        tiff.Bytes[0] = tiff.Bytes[1] = little ? (byte)'I' : (byte)'M';
        tiff.U16(2, 42);
        tiff.U32(4, 8);
        tiff.U16(8, 2);
        tiff.Entry(10, 0x0112, 3, 1, little ? 6u : 6u << 16); // Orientation
        tiff.Entry(22, 0x8825, 4, 1, 38); // GPS pointer
        tiff.U32(34, 0);
        tiff.U16(38, 2);
        tiff.Entry(40, 0x0001, 2, 2, little ? 0x4Eu : 0x4E000000u); // "N"
        tiff.Entry(52, 0x0002, 5, 1, 68);
        tiff.U32(64, 0);
        s_latitude.CopyTo(tiff.Bytes, 68);
        return tiff.Bytes;
    }

    private sealed class TiffWriter(byte[] bytes, bool little)
    {
        public byte[] Bytes => bytes;

        public void U16(int at, ushort value)
        {
            if (little)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at), value);
            }
        }

        public void U32(int at, uint value)
        {
            if (little)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
            }
        }

        public void Entry(int at, ushort tag, ushort type, uint count, uint value)
        {
            U16(at, tag);
            U16(at + 2, type);
            U32(at + 4, count);
            U32(at + 8, value);
        }
    }

    private static bool HasOrientation(byte[] jpeg, bool little)
    {
        int exif = jpeg.AsSpan().IndexOf("Exif\0\0"u8) + 6;
        ushort tag = little ? BinaryPrimitives.ReadUInt16LittleEndian(jpeg.AsSpan(exif + 10)) : BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(exif + 10));
        ushort value = little ? BinaryPrimitives.ReadUInt16LittleEndian(jpeg.AsSpan(exif + 18)) : BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(exif + 18));
        return tag == 0x0112 && value == 6;
    }

    private static byte[] Segment(byte marker, byte[] payload)
    {
        byte[] segment = new byte[4 + payload.Length];
        segment[0] = 0xFF;
        segment[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(payload.Length + 2));
        payload.CopyTo(segment, 4);
        return segment;
    }

    private static byte[] Jpeg(bool little) =>
    [
        0xFF, 0xD8,
        .. Segment(0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]),
        .. Segment(0xE1, [.. "Exif\0\0"u8, .. Exif(little)]),
        .. Segment(0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. s_xmp]),
        0xFF, 0xDA, 0x00, 0x08, .. s_pixels, 0xFF, 0xD9,
    ];

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), PhotoLocation.Crc32.Of(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }

    private static byte[] Png() =>
    [
        0x89, .. "PNG"u8, 0x0D, 0x0A, 0x1A, 0x0A,
        .. Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]),
        .. Chunk("eXIf", Exif(little: false)),
        .. Chunk("iTXt", [.. "XML:com.adobe.xmp\0"u8, 0, 0, 0, 0, .. s_xmp]),
        .. Chunk("IDAT", s_pixels),
        .. Chunk("IEND", []),
    ];

    private static byte[] RiffChunk(string type, byte[] data)
    {
        byte[] chunk = new byte[8 + data.Length + (data.Length & 1)];
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 0);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), data.Length);
        data.CopyTo(chunk, 8);
        return chunk;
    }

    private static byte[] WebP()
    {
        byte[] body =
        [
            .. "WEBP"u8,
            .. RiffChunk("VP8X", [0x0C, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
            .. RiffChunk("VP8 ", s_pixels),
            .. RiffChunk("EXIF", Exif(little: true)),
            .. RiffChunk("XMP ", [.. s_xmp, 0x0A]),
        ];
        byte[] header = [.. "RIFF"u8, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), body.Length);
        return [.. header, .. body];
    }
}
