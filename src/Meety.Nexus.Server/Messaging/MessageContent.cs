using System.Globalization;
using System.Text;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What may be stored as the text of a message and as a reaction.</summary>
public static class MessageContent
{
    private const int CombiningKeycap = 0x20E3;

    /// <summary>Text as it is stored: trimmed, 1 to <see cref="Message.MaxTextLength"/> characters, no control characters
    /// except line breaks and tabs.</summary>
    /// <returns><c>null</c> if it is not acceptable.</returns>
    public static string? CleanText(string? text)
    {
        string? trimmed = text?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > Message.MaxTextLength
            || trimmed.Any(character => char.IsControl(character) && character is not ('\n' or '\t'))
            ? null
            : trimmed;
    }

    /// <summary>One emoji, with the characters that belong to it (skin tones, joiners, flags, keycaps), and nothing else.</summary>
    /// <returns><c>null</c> if it is not one.</returns>
    public static string? CleanEmoji(string? emoji)
    {
        if (string.IsNullOrEmpty(emoji) || emoji.Length > Reaction.MaxEmojiLength || new StringInfo(emoji).LengthInTextElements != 1)
        {
            return null;
        }

        bool keycap = emoji.Contains((char)CombiningKeycap, StringComparison.Ordinal);
        bool symbol = false;
        foreach (Rune rune in emoji.EnumerateRunes())
        {
            int value = rune.Value;
            bool pictograph = IsPictograph(value);
            if (!pictograph && !IsJoining(value, keycap))
            {
                return null;
            }

            // A keycap is a digit, '#' or '*' with the combining keycap: that mark makes it a symbol.
            symbol |= pictograph || value == CombiningKeycap;
        }

        return symbol ? emoji : null;
    }

    /// <summary>Joiners, variation selectors, the tags of subdivision flags, and the base of a keycap.</summary>
    private static bool IsJoining(int value, bool keycap) =>
        value is 0x200D or 0xFE0E or 0xFE0F or CombiningKeycap or (>= 0xE0020 and <= 0xE007F)
        || (keycap && value is '#' or '*' or (>= '0' and <= '9'));

    /// <summary>The blocks of emoji and the older symbols that are shown as emoji.</summary>
    private static bool IsPictograph(int value) =>
        value is (>= 0x1F000 and <= 0x1FAFF) or (>= 0x2600 and <= 0x27BF) or (>= 0x2300 and <= 0x23FF)
            or (>= 0x2B00 and <= 0x2BFF) or (>= 0x2190 and <= 0x21FF) or (>= 0x25A0 and <= 0x25FF) or (>= 0x2934 and <= 0x2935)
            or 0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x3030 or 0x303D or 0x3297 or 0x3299;
}
