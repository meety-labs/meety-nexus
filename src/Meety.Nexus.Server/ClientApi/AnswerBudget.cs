using System.Text.Json;
using static Meety.Nexus.Server.ClientApi.ConversationEndpoints;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>An answer with messages stays well below the smallest answer limit of a client: the desktop app takes 4 MiB.
/// Text that JSON escapes takes up to six bytes a character, so 100 long messages can come near it.</summary>
internal static class AnswerBudget
{
    public const int Bytes = 2 * 1024 * 1024;

    /// <summary>The newest messages that fit beside <paramref name="root"/>, at least one.</summary>
    /// <param name="messages">Oldest first.</param>
    /// <param name="root">Counts as well.</param>
    /// <param name="options">As in the answer.</param>
    /// <returns>Oldest first; <c>All</c> if nothing was left out.</returns>
    public static (MessageItem[] Kept, bool All) Newest(IReadOnlyList<MessageItem> messages, MessageItem? root, JsonSerializerOptions options)
    {
        long left = Bytes - (root is null ? 0 : Size(root, options));
        int first = messages.Count;
        while (first > 0 && (left -= Size(messages[first - 1], options) + 1) >= 0)
        {
            first--;
        }

        first = Math.Min(first, Math.Max(messages.Count - 1, 0));
        return first == 0 ? ([.. messages], true) : ([.. messages.Skip(first)], false);
    }

    /// <summary>How many of the first changes fit, at least one.</summary>
    public static int OldestThatFit(IReadOnlyList<MessageItem> messages, JsonSerializerOptions options)
    {
        long left = Bytes;
        int count = 0;
        while (count < messages.Count && (left -= Size(messages[count], options) + 1) >= 0)
        {
            count++;
        }

        return Math.Max(count, Math.Min(1, messages.Count));
    }

    private static int Size(MessageItem message, JsonSerializerOptions options) => JsonSerializer.SerializeToUtf8Bytes(message, options).Length;
}
