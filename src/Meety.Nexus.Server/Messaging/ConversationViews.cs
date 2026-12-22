using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Messaging;

public enum ConversationOutcome
{
    Done,

    /// <summary>There is no such conversation, or the user is not in it: the same answer for both.</summary>
    NotFound,

    /// <summary>Only owners may do this.</summary>
    OwnersOnly,

    /// <summary>Not possible in a direct conversation.</summary>
    Direct,

    /// <summary>A user to add cannot be found, is disabled, or is the own user.</summary>
    UserNotFound,

    TooManyMembers,

    MessageNotFound,

    /// <summary>Only the author may change a message.</summary>
    NotTheAuthor,

    /// <summary>The request ID was used for another text.</summary>
    RequestIdReused,

    /// <summary>Threads have one level: a reply cannot have replies.</summary>
    NestedThread,

    /// <summary>The message has as many different emoji as it may have.</summary>
    TooManyReactions,
}

/// <summary>A message as a member sees it: without author once the account was deleted, without text once deleted. See the
/// Client API for the fields.</summary>
public sealed record MessageView(
    Guid Id, long Sequence, Person? Author, MessageKind Kind, string? Text, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt,
    DateTimeOffset? DeletedAt, long ChangedIn, Guid? ThreadId, int Replies, DateTimeOffset? LastReplyAt)
{
    /// <summary>Each emoji once, in the order in which it was first put on the message.</summary>
    public IReadOnlyList<ReactionView> Reactions { get; init; } = [];
}

/// <summary>An emoji on a message: how many put it there, whether the own user did, and the first of them.</summary>
public sealed record ReactionView(string Emoji, int Count, bool Mine, IReadOnlyList<Guid> Users);

public sealed record MemberView(Person Person, MemberRole Role, DateTimeOffset JoinedAt);

/// <summary>A line in the list of conversations: up to three others to name it, the newest visible message, and the unread
/// messages of others (at most <see cref="Conversations.UnreadCap"/>).</summary>
public sealed record ConversationSummary(
    Guid Id, ConversationKind Kind, string? Name, IReadOnlyList<Person> Others, int Members, MemberRole Role, MessageView? Last,
    int Unread, long ReadUpTo, long Version, DateTimeOffset ActiveAt);

/// <summary>A conversation with all members, as the own user sees it.</summary>
public sealed record ConversationDetails(
    Guid Id, ConversationKind Kind, string? Name, HistoryRule History, MemberRole Role, IReadOnlyList<MemberView> Members,
    long VisibleAfter, long ReadUpTo, long LastSequence, long Version, DateTimeOffset CreatedAt);

/// <summary>Messages, oldest first, and the version up to which they are complete. <c>Complete</c> is <c>false</c> for history
/// when there are older messages, and for changes when there were too many.</summary>
public sealed record MessagePage(IReadOnlyList<MessageView> Messages, long Version, bool Complete);
