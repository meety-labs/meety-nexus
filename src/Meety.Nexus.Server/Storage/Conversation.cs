namespace Meety.Nexus.Server.Storage;

public enum ConversationKind
{
    /// <summary>Two users, always the same two.</summary>
    Direct,

    /// <summary>Members that its owners choose; it may have a name.</summary>
    Group,
}

/// <summary>What new members of a group can read.</summary>
public enum HistoryRule
{
    /// <summary>Only what is written after they have joined.</summary>
    Joined,

    /// <summary>Everything that is still there.</summary>
    All,
}

public enum MemberRole
{
    Member,

    /// <summary>Adds and removes members, renames, chooses the history rule.</summary>
    Owner,
}

public enum MessageKind
{
    Text,
}

/// <summary>A private place to write in: its members, and their messages. The row is also the lock for everything in it,
/// taken after the row of the acting user (see <see cref="Changes"/>), so changes to one conversation happen one after
/// another and commit in the order of <see cref="Version"/>.</summary>
public sealed class Conversation
{
    public const int MaxNameLength = 64;

    public required Guid Id { get; init; }

    public required ConversationKind Kind { get; init; }

    /// <summary>Of a group; a direct conversation has none.</summary>
    public string? Name { get; set; }

    /// <summary>Of a direct conversation: both user IDs, the smaller first, so that a pair has one conversation.</summary>
    public string? PairKey { get; init; }

    public HistoryRule History { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The sequence of the newest message; 0 before the first.</summary>
    public long LastSequence { get; set; }

    /// <summary>Grows with every change: a message, an edit, a deletion, members, name or rule.</summary>
    public long Version { get; set; }

    /// <summary>Of the newest message, or of the creation. The list of conversations is in this order.</summary>
    public required DateTimeOffset ActiveAt { get; set; }
}

/// <summary>A user in a conversation. Leaving deletes the row, so the conversation is gone for them.</summary>
public sealed class ConversationMember
{
    public required Guid ConversationId { get; init; }

    public required Guid UserId { get; init; }

    public MemberRole Role { get; set; }

    public required DateTimeOffset JoinedAt { get; init; }

    /// <summary>Messages after this sequence are visible to the member: set when they join, raised when they clear the
    /// history for themselves.</summary>
    public required long VisibleAfter { get; set; }

    /// <summary>The highest sequence that the member has read on any device. It only grows.</summary>
    public long ReadUpTo { get; set; }
}

/// <summary>One entry in a conversation. A deleted message keeps its place without text.</summary>
public sealed class Message
{
    public const int MaxTextLength = 4000;

    public required Guid Id { get; init; }

    public required Guid ConversationId { get; init; }

    /// <summary>Its place: 1, 2, 3 and so on in each conversation.</summary>
    public required long Sequence { get; init; }

    /// <summary>Missing once the author's account is deleted.</summary>
    public Guid? AuthorId { get; init; }

    /// <summary>Chosen by the author's client, the same when it repeats the request.</summary>
    public required Guid RequestId { get; init; }

    public MessageKind Kind { get; init; }

    /// <summary>Plain text; missing once deleted.</summary>
    public string? Text { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? EditedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>The <see cref="Conversation.Version"/> of its last change.</summary>
    public required long ChangedIn { get; set; }

    /// <summary>Grows only when the text or the files change, or the message is deleted: an edit names the revision it
    /// began from. Reactions and replies leave it.</summary>
    public long ContentRevision { get; set; } = 1;

    /// <summary>SHA-256 of what was sent: conversation, thread, text and files. A repeated send is compared with it, so a
    /// retry after an edit is still the same send. Missing for messages from before it was kept.</summary>
    public byte[]? RequestHash { get; init; }

    /// <summary>For a reply: the message of the conversation that the thread belongs to. Threads have one level, so it
    /// is never a reply itself.</summary>
    public Guid? ThreadId { get; init; }

    /// <summary>For a message of the conversation: its replies that are not deleted.</summary>
    public int Replies { get; set; }

    public DateTimeOffset? LastReplyAt { get; set; }
}

/// <summary>An emoji that a member put on a message. A member puts each emoji once on a message.</summary>
public sealed class Reaction
{
    /// <summary>In UTF-16 code units: one emoji with its modifiers, such as a family or a flag.</summary>
    public const int MaxEmojiLength = 32;

    /// <summary>Different emoji on one message.</summary>
    public const int MaxKinds = 20;

    public required Guid MessageId { get; init; }

    public required Guid UserId { get; init; }

    public required string Emoji { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
