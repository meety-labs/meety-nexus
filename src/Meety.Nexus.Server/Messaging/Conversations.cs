using System.Data;
using System.Globalization;
using System.Text;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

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

/// <summary>Private conversations between users, and their messages. Every request checks the membership of the own user
/// on the server, and a non-member learns nothing, not even whether the conversation exists. Every change locks the row of
/// the acting user and then the conversation, so the changes to one conversation happen one after another.</summary>
public sealed partial class Conversations(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, IOptions<MessagingOptions> options, IEnumerable<INotifier> notifiers,
    ILogger<Conversations> logger)
{
    public const int UnreadCap = 99;
    public const int PageSize = 50;
    public const int MaxPageSize = 100;
    public const int ListSize = 50;

    /// <summary>Users named with each emoji of a message; the count covers all.</summary>
    public const int ReactionUsers = 10;

    /// <summary>Changes in one answer; with more the client loads the newest page anew.</summary>
    public const int MaxChanges = 200;

    public bool IsOn => options.Value.Enabled;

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

        bool keycap = emoji.Contains('\u20E3', StringComparison.Ordinal);
        bool symbol = false;
        foreach (Rune rune in emoji.EnumerateRunes())
        {
            int value = rune.Value;
            bool joining = value is 0x200D or 0xFE0E or 0xFE0F or 0x20E3 or (>= 0xE0020 and <= 0xE007F)
                || (keycap && value is '#' or '*' or (>= '0' and <= '9'));
            bool pictograph = value is (>= 0x1F000 and <= 0x1FAFF) or (>= 0x2600 and <= 0x27BF) or (>= 0x2300 and <= 0x23FF)
                or (>= 0x2B00 and <= 0x2BFF) or (>= 0x2190 and <= 0x21FF) or (>= 0x25A0 and <= 0x25FF) or (>= 0x2934 and <= 0x2935)
                or 0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x3030 or 0x303D or 0x3297 or 0x3299;
            if (!joining && !pictograph)
            {
                return null;
            }

            symbol |= pictograph || value == 0x20E3;
        }

        return symbol ? emoji : null;
    }

    /// <summary>The conversations of the own user, the most recently active first. To continue, <c>before</c> is the
    /// <c>ActiveAt</c> and ID of the last one so far.</summary>
    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(
        SignedInDevice device, (DateTimeOffset ActiveAt, Guid Id)? before, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            IQueryable<Conversation> mine =
                from member in database.ConversationMembers
                where member.UserId == me
                join conversation in database.Conversations on member.ConversationId equals conversation.Id
                select conversation;
            if (before is { } after)
            {
                mine = mine.Where(conversation => conversation.ActiveAt < after.ActiveAt
                    || (conversation.ActiveAt == after.ActiveAt && conversation.Id.CompareTo(after.Id) < 0));
            }

            var rows = await (
                from conversation in mine.OrderByDescending(row => row.ActiveAt).ThenByDescending(row => row.Id).Take(Math.Clamp(limit, 1, ListSize))
                join member in database.ConversationMembers on new { Id = conversation.Id, User = me } equals new { Id = member.ConversationId, User = member.UserId }
                select new
                {
                    Conversation = conversation,
                    Member = member,
                    Members = database.ConversationMembers.Count(other => other.ConversationId == conversation.Id),
                    Others = (
                        from other in database.ConversationMembers
                        where other.ConversationId == conversation.Id && other.UserId != me
                        join user in database.Users on other.UserId equals user.Id
                        orderby other.JoinedAt, user.Id
                        select new Person(user.Id, user.LoginName, user.DisplayName, user.Picture)).Take(3).ToList(),
                    Last = database.Messages
                        .Where(message => message.ConversationId == conversation.Id && message.Sequence > member.VisibleAfter
                            && message.ThreadId == null)
                        .OrderByDescending(message => message.Sequence)
                        .Select(message => message.Id)
                        .FirstOrDefault(),
                    Unread = database.Messages
                        .Where(message => message.ConversationId == conversation.Id
                            && message.Sequence > member.VisibleAfter && message.Sequence > member.ReadUpTo
                            && message.ThreadId == null && message.DeletedAt == null && (message.AuthorId == null || message.AuthorId != me))
                        .Take(UnreadCap).Count(),
                })
                .AsSplitQuery().ToListAsync(cancellationToken).ConfigureAwait(false);

            Guid[] lastIds = [.. rows.Select(row => row.Last).Where(id => id != Guid.Empty)];
            List<MessageView> lastViews = await Views(database, database.Messages.Where(message => lastIds.Contains(message.Id)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            Dictionary<Guid, MessageView> last = (await WithReactionsAsync(database, me, lastViews, cancellationToken).ConfigureAwait(false))
                .ToDictionary(message => message.Id);
            return [.. rows
                .OrderByDescending(row => row.Conversation.ActiveAt).ThenByDescending(row => row.Conversation.Id)
                .Select(row => new ConversationSummary(
                    row.Conversation.Id, row.Conversation.Kind, row.Conversation.Name, row.Others, row.Members, row.Member.Role,
                    last.GetValueOrDefault(row.Last), row.Unread, row.Member.ReadUpTo, row.Conversation.Version, row.Conversation.ActiveAt))];
        }
    }

    /// <returns><c>null</c> if the own user is not a member.</returns>
    public async Task<ConversationDetails?> GetAsync(SignedInDevice device, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await DetailsAsync(database, device.User.Id, id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The newest page, or the page before a sequence, or the changes since a version: of the messages of the
    /// conversation, or with <paramref name="thread"/> of that message and its replies.</summary>
    /// <returns><see cref="ConversationOutcome.NotFound"/> if the own user is not a member,
    /// <see cref="ConversationOutcome.MessageNotFound"/> if the thread is not a visible message of the conversation.</returns>
    public async Task<(ConversationOutcome Outcome, MessagePage? Page)> MessagesAsync(
        SignedInDevice device, Guid id, Guid? thread, long? before, long? since, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        limit = Math.Clamp(limit, 1, MaxPageSize);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            // One snapshot: the version and the messages belong together.
            await using var transaction = (await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
                .ConfigureAwait(false)).ConfigureAwait(false);
            var found = await (
                from member in database.ConversationMembers
                where member.ConversationId == id && member.UserId == me
                join conversation in database.Conversations on member.ConversationId equals conversation.Id
                select new { member.VisibleAfter, conversation.Version })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                return (ConversationOutcome.NotFound, null);
            }

            IQueryable<Message> visible = database.Messages.Where(message => message.ConversationId == id && message.Sequence > found.VisibleAfter);
            if (thread is { } root)
            {
                bool rootVisible = await visible.AnyAsync(message => message.Id == root && message.ThreadId == null, cancellationToken).ConfigureAwait(false);
                if (!rootVisible)
                {
                    return (ConversationOutcome.MessageNotFound, null);
                }

                visible = visible.Where(message => message.Id == root || message.ThreadId == root);
            }
            else
            {
                visible = visible.Where(message => message.ThreadId == null);
            }

            if (since is { } version)
            {
                List<MessageView> changed = await Views(database, visible.Where(message => message.ChangedIn > version)
                    .OrderBy(message => message.ChangedIn).Take(MaxChanges + 1))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                return (ConversationOutcome.Done, changed.Count > MaxChanges
                    ? new MessagePage([], found.Version, false)
                    : new MessagePage(
                        await WithReactionsAsync(database, me, [.. changed.OrderBy(message => message.Sequence)], cancellationToken).ConfigureAwait(false),
                        found.Version, true));
            }

            if (before is { } sequence)
            {
                visible = visible.Where(message => message.Sequence < sequence);
            }

            List<MessageView> page = await Views(database, visible.OrderByDescending(message => message.Sequence).Take(limit + 1))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return (ConversationOutcome.Done, new MessagePage(
                await WithReactionsAsync(database, me, [.. page.Take(limit).OrderBy(message => message.Sequence)], cancellationToken).ConfigureAwait(false),
                found.Version, page.Count <= limit));
        }
    }

    /// <summary>Opens the conversation with another user; there is one per pair.</summary>
    /// <returns>Its ID, and whether it is new.</returns>
    public async Task<(ConversationOutcome Outcome, Guid Id, bool Created)> OpenDirectAsync(
        SignedInDevice device, Guid other, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        string pair = me.CompareTo(other) < 0 ? $"{me:N}:{other:N}" : $"{other:N}:{me:N}";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await changes.RunAsync([me, other], async change =>
                {
                    await change.RequireSignedInAsync(device).ConfigureAwait(false);
                    Guid? existing = await change.Database.Conversations.Where(row => row.PairKey == pair).Select(row => (Guid?)row.Id)
                        .FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
                    if (existing is { } known)
                    {
                        return (ConversationOutcome.Done, known, false);
                    }

                    if (other == me || !await FindableAsync(change.Database, [other]).ConfigureAwait(false))
                    {
                        return (ConversationOutcome.UserNotFound, Guid.Empty, false);
                    }

                    Guid id = Guid.CreateVersion7();
                    change.Database.Conversations.Add(new Conversation
                    {
                        Id = id,
                        Kind = ConversationKind.Direct,
                        PairKey = pair,
                        History = HistoryRule.All,
                        CreatedAt = change.Now,
                        ActiveAt = change.Now,
                        Version = 1,
                    });
                    foreach (Guid user in new[] { me, other })
                    {
                        change.Database.ConversationMembers.Add(new ConversationMember
                        {
                            ConversationId = id,
                            UserId = user,
                            Role = MemberRole.Member,
                            JoinedAt = change.Now,
                            VisibleAfter = 0,
                        });
                    }

                    change.TellAboutConversations([me, other]);
                    return (ConversationOutcome.Done, id, true);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (attempt == 0 && IsUnique(exception))
            {
                // The other one opened it at the same moment: the next attempt finds it.
            }
        }
    }

    /// <summary>The own user becomes owner; <c>members</c> are the others.</summary>
    public async Task<(ConversationOutcome Outcome, Guid Id)> CreateGroupAsync(
        SignedInDevice device, string? name, HistoryRule history, IReadOnlyCollection<Guid> members, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(members);
        Guid me = device.User.Id;
        Guid[] others = [.. members.Distinct()];
        if (others.Length + 1 > options.Value.MaxMembers)
        {
            return (ConversationOutcome.TooManyMembers, Guid.Empty);
        }

        return await changes.RunAsync([me, .. others], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (others.Contains(me) || !await FindableAsync(change.Database, others).ConfigureAwait(false))
            {
                return (ConversationOutcome.UserNotFound, Guid.Empty);
            }

            Guid id = Guid.CreateVersion7();
            change.Database.Conversations.Add(new Conversation
            {
                Id = id,
                Kind = ConversationKind.Group,
                Name = name,
                History = history,
                CreatedAt = change.Now,
                ActiveAt = change.Now,
                Version = 1,
            });
            foreach (Guid user in others.Prepend(me))
            {
                change.Database.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = id,
                    UserId = user,
                    Role = user == me ? MemberRole.Owner : MemberRole.Member,
                    JoinedAt = change.Now,
                    VisibleAfter = 0,
                });
            }

            change.TellAboutConversations([me, .. others]);
            return (ConversationOutcome.Done, id);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Name and history rule of a group; <c>null</c> leaves one as it is. An empty name removes it.</summary>
    public Task<ConversationOutcome> ChangeAsync(
        SignedInDevice device, Guid id, string? name, HistoryRule? history, CancellationToken cancellationToken) =>
        InConversationAsync(device, id, [], async (change, conversation, member, members) =>
        {
            if (conversation.Kind == ConversationKind.Direct)
            {
                return ConversationOutcome.Direct;
            }

            if (member.Role != MemberRole.Owner)
            {
                return ConversationOutcome.OwnersOnly;
            }

            if (name is not null)
            {
                conversation.Name = name.Length == 0 ? null : name;
            }

            conversation.History = history ?? conversation.History;
            conversation.Version++;
            change.TellAboutConversations(members);
            return await Task.FromResult(ConversationOutcome.Done).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Owners add users. Who is a member already stays as they are.</summary>
    public Task<ConversationOutcome> AddMembersAsync(SignedInDevice device, Guid id, IReadOnlyCollection<Guid> users, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        Guid[] added = [.. users.Distinct()];
        return InConversationAsync(device, id, added, async (change, conversation, member, members) =>
        {
            if (conversation.Kind == ConversationKind.Direct)
            {
                return ConversationOutcome.Direct;
            }

            if (member.Role != MemberRole.Owner)
            {
                return ConversationOutcome.OwnersOnly;
            }

            Guid[] joining = [.. added.Except(members)];
            if (!await FindableAsync(change.Database, joining).ConfigureAwait(false))
            {
                return ConversationOutcome.UserNotFound;
            }

            if (members.Count + joining.Length > options.Value.MaxMembers)
            {
                return ConversationOutcome.TooManyMembers;
            }

            long visibleAfter = conversation.History == HistoryRule.All ? 0 : conversation.LastSequence;
            foreach (Guid user in joining)
            {
                change.Database.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = id,
                    UserId = user,
                    Role = MemberRole.Member,
                    JoinedAt = change.Now,
                    VisibleAfter = visibleAfter,
                    ReadUpTo = visibleAfter,
                });
            }

            if (joining.Length > 0)
            {
                conversation.Version++;
                change.TellAboutConversations([.. members, .. joining]);
            }

            return ConversationOutcome.Done;
        }, cancellationToken);
    }

    /// <summary>Owners remove members; everybody can remove themselves. When the last owner goes, the member who has been in
    /// it longest becomes owner. Removing somebody who is not a member changes nothing.</summary>
    public Task<ConversationOutcome> RemoveMemberAsync(SignedInDevice device, Guid id, Guid user, CancellationToken cancellationToken) =>
        InConversationAsync(device, id, [], async (change, conversation, member, members) =>
        {
            if (conversation.Kind == ConversationKind.Direct)
            {
                return ConversationOutcome.Direct;
            }

            if (user != device.User.Id && member.Role != MemberRole.Owner)
            {
                return ConversationOutcome.OwnersOnly;
            }

            if (!members.Contains(user))
            {
                return ConversationOutcome.Done;
            }

            await change.Database.ConversationMembers.Where(row => row.ConversationId == id && row.UserId == user)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            if (!await change.Database.ConversationMembers.AnyAsync(row => row.ConversationId == id && row.Role == MemberRole.Owner, CancellationToken.None)
                .ConfigureAwait(false))
            {
                // The last owner has gone: the member who has been in it longest takes over.
                ConversationMember? next = await change.Database.ConversationMembers.AsTracking().Where(row => row.ConversationId == id)
                    .OrderBy(row => row.JoinedAt).ThenBy(row => row.UserId).FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
                if (next is null)
                {
                    // Nobody is left: the conversation goes with its messages, since nobody can read them any more.
                    await change.Database.Conversations.Where(row => row.Id == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
                    change.TellAboutConversations(members);
                    return ConversationOutcome.Done;
                }

                next.Role = MemberRole.Owner;
            }

            conversation.Version++;
            change.TellAboutConversations(members);
            return ConversationOutcome.Done;
        }, cancellationToken);

    /// <summary>Owners make members owners, or owners members. The last owner stays one.</summary>
    public Task<ConversationOutcome> SetRoleAsync(SignedInDevice device, Guid id, Guid user, MemberRole role, CancellationToken cancellationToken) =>
        InConversationAsync(device, id, [], async (change, conversation, member, members) =>
        {
            if (conversation.Kind == ConversationKind.Direct)
            {
                return ConversationOutcome.Direct;
            }

            if (member.Role != MemberRole.Owner)
            {
                return ConversationOutcome.OwnersOnly;
            }

            ConversationMember? target = await change.Database.ConversationMembers.AsTracking()
                .FirstOrDefaultAsync(row => row.ConversationId == id && row.UserId == user, CancellationToken.None).ConfigureAwait(false);
            if (target is null)
            {
                return ConversationOutcome.UserNotFound;
            }

            if (target.Role == role)
            {
                return ConversationOutcome.Done;
            }

            if (role == MemberRole.Member && !await change.Database.ConversationMembers
                .AnyAsync(row => row.ConversationId == id && row.Role == MemberRole.Owner && row.UserId != user, CancellationToken.None).ConfigureAwait(false))
            {
                return ConversationOutcome.OwnersOnly; // Somebody has to stay owner.
            }

            target.Role = role;
            conversation.Version++;
            change.TellAboutConversations(members);
            return ConversationOutcome.Done;
        }, cancellationToken);

    /// <summary>Repeating the request ID with the same text returns the same message. With <paramref name="thread"/> it is a
    /// reply to that message: it does not move the conversation up and does not count as unread, and the message shows how
    /// many replies it has.</summary>
    public async Task<(ConversationOutcome Outcome, MessageView? Message)> SendAsync(
        SignedInDevice device, Guid id, Guid? thread, Guid requestId, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        Guid? sent = null;
        ConversationOutcome outcome = await InConversationAsync(device, id, [], async (change, conversation, member, members) =>
        {
            Message? known = await change.Database.Messages
                .FirstOrDefaultAsync(row => row.AuthorId == me && row.RequestId == requestId, CancellationToken.None).ConfigureAwait(false);
            if (known is not null)
            {
                sent = known.Id;
                return known.ConversationId == id && known.ThreadId == thread && known.Text == text
                    ? ConversationOutcome.Done
                    : ConversationOutcome.RequestIdReused;
            }

            Message? root = null;
            if (thread is { } rootId)
            {
                root = await change.Database.Messages.AsTracking()
                    .FirstOrDefaultAsync(row => row.Id == rootId && row.ConversationId == id && row.Sequence > member.VisibleAfter, CancellationToken.None)
                    .ConfigureAwait(false);
                if (root is null)
                {
                    return ConversationOutcome.MessageNotFound;
                }

                if (root.ThreadId is not null)
                {
                    return ConversationOutcome.NestedThread;
                }
            }

            conversation.LastSequence++;
            conversation.Version++;
            if (root is null)
            {
                conversation.ActiveAt = change.Now;
            }
            else
            {
                root.Replies++;
                root.LastReplyAt = change.Now;
                root.ChangedIn = conversation.Version;
            }

            Message message = new()
            {
                Id = Guid.CreateVersion7(),
                ConversationId = id,
                Sequence = conversation.LastSequence,
                AuthorId = me,
                RequestId = requestId,
                Kind = MessageKind.Text,
                Text = text,
                CreatedAt = change.Now,
                ChangedIn = conversation.Version,
                ThreadId = thread,
            };
            change.Database.Messages.Add(message);
            if (root is null)
            {
                // Whoever writes in the conversation has read it. A reply says nothing about the conversation.
                await change.Database.ConversationMembers.Where(row => row.ConversationId == id && row.UserId == me)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.ReadUpTo, conversation.LastSequence), CancellationToken.None).ConfigureAwait(false);
            }

            sent = message.Id;
            change.TellAboutConversations(members);
            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        if (outcome != ConversationOutcome.Done || sent is null)
        {
            return (outcome, null);
        }

        Metrics.MessagesSent.Add(1);
        return (outcome, await MessageAsync(sent.Value, me, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Authors change the text of their own messages, as long as they are members.</summary>
    public async Task<(ConversationOutcome Outcome, MessageView? Message)> EditAsync(
        SignedInDevice device, Guid id, Guid messageId, string text, CancellationToken cancellationToken)
    {
        ConversationOutcome outcome = await ChangeMessageAsync(device, id, messageId, (message, change) =>
        {
            if (message.DeletedAt is not null)
            {
                return null; // Nothing left to edit.
            }

            if (message.Text == text)
            {
                return false;
            }

            message.Text = text;
            message.EditedAt = change.Now;
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return outcome == ConversationOutcome.Done
            ? (outcome, await MessageAsync(messageId, device.User.Id, cancellationToken).ConfigureAwait(false))
            : (outcome, null);
    }

    /// <summary>Puts an emoji on a visible message that is not deleted, or takes it away; each member puts each emoji once.
    /// Repeating it changes nothing. A change counts as a change of the message, so the other members catch up with it.</summary>
    public async Task<(ConversationOutcome Outcome, MessageView? Message)> ReactAsync(
        SignedInDevice device, Guid id, Guid messageId, string emoji, bool on, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        ConversationOutcome outcome = await InConversationAsync(device, id, [], async (change, conversation, member, members) =>
        {
            Message? message = await change.Database.Messages.AsTracking()
                .FirstOrDefaultAsync(row => row.Id == messageId && row.ConversationId == id && row.Sequence > member.VisibleAfter
                    && row.DeletedAt == null, CancellationToken.None)
                .ConfigureAwait(false);
            if (message is null)
            {
                return ConversationOutcome.MessageNotFound;
            }

            Reaction? known = await change.Database.Reactions.AsTracking()
                .FirstOrDefaultAsync(row => row.MessageId == messageId && row.UserId == me && row.Emoji == emoji, CancellationToken.None)
                .ConfigureAwait(false);
            if (on == (known is not null))
            {
                return ConversationOutcome.Done;
            }

            if (known is not null)
            {
                change.Database.Reactions.Remove(known);
            }
            else
            {
                List<string> kinds = await change.Database.Reactions.Where(row => row.MessageId == messageId).Select(row => row.Emoji)
                    .Distinct().ToListAsync(CancellationToken.None).ConfigureAwait(false);
                if (!kinds.Contains(emoji) && kinds.Count >= Reaction.MaxKinds)
                {
                    return ConversationOutcome.TooManyReactions;
                }

                change.Database.Reactions.Add(new Reaction { MessageId = messageId, UserId = me, Emoji = emoji, CreatedAt = change.Now });
            }

            conversation.Version++;
            message.ChangedIn = conversation.Version;
            change.TellAboutConversations(members);
            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        return outcome == ConversationOutcome.Done
            ? (outcome, await MessageAsync(messageId, me, cancellationToken).ConfigureAwait(false))
            : (outcome, null);
    }

    /// <summary>The message keeps its place without its text. Repeating it changes nothing.</summary>
    public Task<ConversationOutcome> DeleteAsync(SignedInDevice device, Guid id, Guid messageId, CancellationToken cancellationToken) =>
        ChangeMessageAsync(device, id, messageId, (message, change) =>
        {
            if (message.DeletedAt is not null)
            {
                return false;
            }

            message.Text = null;
            message.EditedAt = null;
            message.DeletedAt = change.Now;
            return true; // Its reactions go with the text.
        }, cancellationToken);

    /// <summary>Marks messages as read on all devices of the user. It only ever moves forward, and not past the newest
    /// message. Every write of the own membership holds the own user's lock, so no conversation lock is needed.</summary>
    public async Task<ConversationOutcome> ReadAsync(SignedInDevice device, Guid id, long upTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return await changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            var found = await (
                from member in change.Database.ConversationMembers.AsTracking()
                where member.ConversationId == id && member.UserId == me
                join conversation in change.Database.Conversations on member.ConversationId equals conversation.Id
                select new { member, conversation.LastSequence })
                .FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (found is null)
            {
                return ConversationOutcome.NotFound;
            }

            long read = Math.Min(upTo, found.LastSequence);
            if (read > found.member.ReadUpTo)
            {
                found.member.ReadUpTo = read;
                change.TellAboutConversations([me]); // The other devices of the same user.
            }

            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tells the other members that the own user is typing, in the conversation or in a thread of it. Nothing is
    /// saved; the notice says "now" and is repeated while the user types.</summary>
    public async Task<ConversationOutcome> TypingAsync(SignedInDevice device, Guid id, Guid? thread, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            List<Guid> members = await database.ConversationMembers.Where(row => row.ConversationId == id).Select(row => row.UserId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (!members.Contains(me))
            {
                return ConversationOutcome.NotFound;
            }

            if (thread is { } root && !await database.Messages
                .AnyAsync(row => row.Id == root && row.ConversationId == id && row.ThreadId == null, cancellationToken).ConfigureAwait(false))
            {
                return ConversationOutcome.MessageNotFound;
            }

            Guid[] others = [.. members.Where(user => user != me)];
            foreach (INotifier notifier in notifiers)
            {
                try
                {
                    notifier.Typing(id, me, thread, others);
                }
#pragma warning disable CA1031 // A notice that does not arrive changes nothing.
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    TypingNotTold(logger, exception);
                }
            }

            return ConversationOutcome.Done;
        }
    }

    private Task<ConversationOutcome> ChangeMessageAsync(
        SignedInDevice device, Guid id, Guid messageId, Func<Message, Change, bool?> apply, CancellationToken cancellationToken) =>
        InConversationAsync(device, id, [], async (change, conversation, member, members) =>
        {
            Message? message = await change.Database.Messages.AsTracking()
                .FirstOrDefaultAsync(row => row.Id == messageId && row.ConversationId == id && row.Sequence > member.VisibleAfter, CancellationToken.None)
                .ConfigureAwait(false);
            if (message is null)
            {
                return ConversationOutcome.MessageNotFound;
            }

            if (message.AuthorId != device.User.Id)
            {
                return ConversationOutcome.NotTheAuthor;
            }

            bool? changed = apply(message, change);
            if (changed is null)
            {
                return ConversationOutcome.MessageNotFound;
            }

            if (changed.Value)
            {
                conversation.Version++;
                message.ChangedIn = conversation.Version;
                if (message.DeletedAt is not null)
                {
                    await change.Database.Reactions.Where(row => row.MessageId == message.Id).ExecuteDeleteAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                }

                if (message.DeletedAt is not null && message.ThreadId is { } rootId)
                {
                    Message root = await change.Database.Messages.AsTracking().FirstAsync(row => row.Id == rootId, CancellationToken.None)
                        .ConfigureAwait(false);
                    root.Replies = Math.Max(0, root.Replies - 1);
                    root.LastReplyAt = await change.Database.Messages
                        .Where(row => row.ThreadId == rootId && row.DeletedAt == null && row.Id != message.Id)
                        .MaxAsync(row => (DateTimeOffset?)row.CreatedAt, CancellationToken.None).ConfigureAwait(false);
                    root.ChangedIn = conversation.Version;
                }

                change.TellAboutConversations(members);
            }

            return ConversationOutcome.Done;
        }, cancellationToken);

    /// <summary>Runs work as a member, with the acting user and <paramref name="alsoLocked"/> locked, then the conversation.</summary>
    private async Task<ConversationOutcome> InConversationAsync(
        SignedInDevice device, Guid id, Guid[] alsoLocked, Func<Change, Conversation, ConversationMember, IReadOnlyList<Guid>, Task<ConversationOutcome>> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        ConversationOutcome outcome = await changes.RunAsync([me, .. alsoLocked], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            Conversation? conversation = await change.Database.Conversations
                .FromSql($"SELECT * FROM conversations WHERE id = {id} FOR UPDATE").AsTracking()
                .FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            List<Guid> members = conversation is null
                ? []
                : await change.Database.ConversationMembers.Where(row => row.ConversationId == id).Select(row => row.UserId)
                    .ToListAsync(CancellationToken.None).ConfigureAwait(false);
            ConversationMember? member = conversation is null
                ? null
                : await change.Database.ConversationMembers.AsTracking()
                    .FirstOrDefaultAsync(row => row.ConversationId == id && row.UserId == me, CancellationToken.None).ConfigureAwait(false);
            return conversation is null || member is null
                ? ConversationOutcome.NotFound
                : await work(change, conversation, member, members).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (outcome is not (ConversationOutcome.Done or ConversationOutcome.NotFound))
        {
            Refused(logger, outcome);
        }

        return outcome;
    }

    private async Task<MessageView?> MessageAsync(Guid id, Guid me, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            MessageView? message = await Views(database, database.Messages.Where(message => message.Id == id))
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return message is null ? null : (await WithReactionsAsync(database, me, [message], cancellationToken).ConfigureAwait(false))[0];
        }
    }

    /// <summary>The messages with their reactions, as <paramref name="me"/> sees them.</summary>
    private static async Task<IReadOnlyList<MessageView>> WithReactionsAsync(
        NexusDbContext database, Guid me, IReadOnlyList<MessageView> messages, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. messages.Where(message => message.DeletedAt is null).Select(message => message.Id)];
        if (ids.Length == 0)
        {
            return messages;
        }

        var rows = await database.Reactions.Where(row => ids.Contains(row.MessageId))
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.UserId)
            .Select(row => new { row.MessageId, row.UserId, row.Emoji })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return messages;
        }

        ILookup<Guid, ReactionView> reactions = rows
            .GroupBy(row => (row.MessageId, row.Emoji))
            .Select(group => (group.Key.MessageId, View: new ReactionView(
                group.Key.Emoji, group.Count(), group.Any(row => row.UserId == me), [.. group.Take(ReactionUsers).Select(row => row.UserId)])))
            .ToLookup(item => item.MessageId, item => item.View);
        return [.. messages.Select(message => reactions.Contains(message.Id) ? message with { Reactions = [.. reactions[message.Id]] } : message)];
    }

    private static async Task<ConversationDetails?> DetailsAsync(NexusDbContext database, Guid me, Guid id, CancellationToken cancellationToken)
    {
        var found = await (
            from member in database.ConversationMembers
            where member.ConversationId == id && member.UserId == me
            join row in database.Conversations on member.ConversationId equals row.Id
            select new { member, conversation = row })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return null;
        }

        List<MemberView> members = await (
            from member in database.ConversationMembers
            where member.ConversationId == id
            join user in database.Users on member.UserId equals user.Id
            orderby member.JoinedAt, user.Id
            select new MemberView(new Person(user.Id, user.LoginName, user.DisplayName, user.Picture), member.Role, member.JoinedAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        Conversation conversation = found.conversation;
        return new ConversationDetails(
            conversation.Id, conversation.Kind, conversation.Name, conversation.History, found.member.Role, members, found.member.VisibleAfter,
            found.member.ReadUpTo, conversation.LastSequence, conversation.Version, conversation.CreatedAt);
    }

    private static IQueryable<MessageView> Views(NexusDbContext database, IQueryable<Message> messages) =>
        from message in messages
        join user in database.Users on message.AuthorId equals user.Id into authors
        from author in authors.DefaultIfEmpty()
        select new MessageView(
            message.Id, message.Sequence,
            author == null ? null : new Person(author.Id, author.LoginName, author.DisplayName, author.Picture),
            message.Kind, message.Text, message.CreatedAt, message.EditedAt, message.DeletedAt, message.ChangedIn, message.ThreadId,
            message.Replies, message.LastReplyAt);

    /// <summary>Users who can be added: they exist and are not disabled.</summary>
    private static async Task<bool> FindableAsync(NexusDbContext database, Guid[] users) =>
        users.Length == 0 || await database.Users.CountAsync(user => users.Contains(user.Id) && !user.Disabled, CancellationToken.None)
            .ConfigureAwait(false) == users.Length;

    private static bool IsUnique(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    [LoggerMessage(EventId = 2020, Level = LogLevel.Information, Message = "A change to a conversation was refused: {Outcome}")]
    private static partial void Refused(ILogger logger, ConversationOutcome outcome);

    [LoggerMessage(EventId = 2021, Level = LogLevel.Warning, Message = "A notice of typing could not be passed on")]
    private static partial void TypingNotTold(ILogger logger, Exception exception);
}
