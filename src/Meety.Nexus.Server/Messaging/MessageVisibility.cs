using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What a member sees of a conversation: the messages after their history floor (<c>VisibleAfter</c>), and of
/// those the replies only while the message of their thread is visible too. A member who cleared a thread's message, or
/// joined after it, does not see its later replies anywhere: not in changes, news or answers to repeated sends.</summary>
internal static class MessageVisibility
{
    public static IQueryable<Message> Visible(NexusDbContext database, Guid conversation, long visibleAfter) =>
        database.Messages.Where(message => message.ConversationId == conversation && message.Sequence > visibleAfter
            && (message.ThreadId == null
                || database.Messages.Any(root => root.Id == message.ThreadId && root.Sequence > visibleAfter)));
}
