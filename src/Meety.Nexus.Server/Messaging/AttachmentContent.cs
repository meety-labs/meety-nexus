using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What the first bytes of a file say about it.</summary>
/// <param name="ContentType">A type, without parameters.</param>
/// <param name="Width">Of an image whose size could be read.</param>
/// <param name="Height">Of the same.</param>
public sealed record FileFacts(string ContentType, int? Width = null, int? Height = null);

/// <summary>Names and kinds of uploaded files: names are cleaned of anything that could mislead, and kinds are found from the
/// bytes, so a client cannot make the server show something as a picture that is none.</summary>
public static class AttachmentContent
{
    public const string Unknown = "application/octet-stream";

    /// <summary>Kinds that browsers show by themselves, in a page of their own, without running anything: pictures, and sound and
    /// video that they play. Everything else is only downloaded. Pictures are found from their bytes; sound and video may be
    /// declared, which is safe as the type is sent with <c>nosniff</c>: other content does not play, and is never read as a page.</summary>
    private static readonly HashSet<string> s_shownInline = new(StringComparer.Ordinal)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp",
        "video/mp4", "video/webm", "video/ogg",
        "audio/mpeg", "audio/ogg", "audio/wav", "audio/webm", "audio/mp4", "audio/aac", "audio/flac",
    };

    /// <summary>Not as a UTF-8 literal: its first byte is no character of its own.</summary>
    private static readonly byte[] s_png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly byte[] s_webm = [0x1A, 0x45, 0xDF, 0xA3];

    public static bool MayShowInline(string contentType) => s_shownInline.Contains(contentType);

    /// <summary>The last part of a path, in its composed form, without control and formatting characters (such as the
    /// overrides of the writing direction that make "gpj.exe" look like a picture), without spaces and dots at the ends, and
    /// at most <see cref="Attachment.MaxNameLength"/> characters long without cutting a character in two.</summary>
    /// <returns><c>null</c> if nothing remains.</returns>
    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string last = name[(name.LastIndexOfAny(['/', '\\']) + 1)..].Normalize(NormalizationForm.FormC);
        StringBuilder clean = new(last.Length);
        foreach (Rune rune in last.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned))
            {
                clean.Append(rune.ToString());
            }
        }

        string text = clean.ToString().Trim().Trim('.').Trim();
        if (text.Length > Attachment.MaxNameLength)
        {
            text = text[..LongestWhole(text)];
        }

        return text.Length == 0 ? null : text;
    }

    /// <summary>Pictures by their first bytes, with their size: only those may be shown, so only the bytes decide. Other
    /// files keep a declared type that is well formed and no picture, as it is often more exact (a document of an office
    /// program is a ZIP file); without one, the kind from the first bytes, or <see cref="Unknown"/>.</summary>
    public static FileFacts Inspect(ReadOnlySpan<byte> head, string? declaredType)
    {
        if (Image(head) is { } image)
        {
            return image;
        }

        string? declared = WellFormed(declaredType);
        return new FileFacts(declared is not null && !declared.StartsWith("image/", StringComparison.Ordinal) ? declared : Other(head) ?? Unknown);
    }

    private static int LongestWhole(string text)
    {
        int length = 0;
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            int next = elements.ElementIndex + ((string)elements.Current).Length;
            if (next > Attachment.MaxNameLength)
            {
                break;
            }

            length = next;
        }

        return length;
    }

    private static FileFacts? Image(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(s_png) && head.Length >= 24)
        {
            return Sized("image/png", BinaryPrimitives.ReadInt32BigEndian(head[16..]), BinaryPrimitives.ReadInt32BigEndian(head[20..]));
        }

        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
        {
            return head.Length >= 10
                ? Sized("image/gif", BinaryPrimitives.ReadUInt16LittleEndian(head[6..]), BinaryPrimitives.ReadUInt16LittleEndian(head[8..]))
                : new FileFacts("image/gif");
        }

        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
        {
            return WebP(head);
        }

        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
        {
            return Jpeg(head);
        }

        return null;
    }

    private static FileFacts WebP(ReadOnlySpan<byte> head)
    {
        const string type = "image/webp";
        if (head.Length >= 30 && head[12..16].SequenceEqual("VP8X"u8))
        {
            return Sized(type, 1 + (head[24] | head[25] << 8 | head[26] << 16), 1 + (head[27] | head[28] << 8 | head[29] << 16));
        }

        if (head.Length >= 30 && head[12..16].SequenceEqual("VP8 "u8))
        {
            return Sized(type, BinaryPrimitives.ReadUInt16LittleEndian(head[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) & 0x3FFF);
        }

        if (head.Length >= 25 && head[12..16].SequenceEqual("VP8L"u8))
        {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(head[21..]);
            return Sized(type, (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        return new FileFacts(type);
    }

    /// <summary>Walks the segments up to the first frame header, which holds the size.</summary>
    private static FileFacts Jpeg(ReadOnlySpan<byte> head)
    {
        const string type = "image/jpeg";
        int at = 2;
        while (at + 9 <= head.Length && head[at] == 0xFF)
        {
            byte marker = head[at + 1];
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return Sized(type, BinaryPrimitives.ReadUInt16BigEndian(head[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(head[(at + 5)..]));
            }

            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(head[(at + 2)..]);
        }

        return new FileFacts(type);
    }

    private static FileFacts Sized(string type, int width, int height) =>
        width > 0 && height > 0 ? new FileFacts(type, width, height) : new FileFacts(type);

    private static string? Other(ReadOnlySpan<byte> head) =>
        head.StartsWith("%PDF-"u8) ? "application/pdf"
        : head.StartsWith("PK\x03\x04"u8) ? "application/zip"
        : head.Length >= 12 && head[4..8].SequenceEqual("ftyp"u8) ? "video/mp4"
        : head.StartsWith(s_webm) ? "video/webm"
        : head.StartsWith("OggS"u8) ? "audio/ogg"
        : head.StartsWith("ID3"u8) ? "audio/mpeg"
        : head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WAVE"u8) ? "audio/wav"
        : null;

    /// <summary>A type of the form <c>kind/sub</c>, lower case, without parameters; <c>null</c> if it is none.</summary>
    private static string? WellFormed(string? type)
    {
        string? bare = type?.Split(';')[0].Trim().ToLowerInvariant();
        return bare is { Length: > 2 and <= Attachment.MaxContentTypeLength }
            && bare.Count(c => c == '/') == 1 && bare[0] != '/' && bare[^1] != '/'
            && bare.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-' or '_')
            ? bare
            : null;
    }
}
