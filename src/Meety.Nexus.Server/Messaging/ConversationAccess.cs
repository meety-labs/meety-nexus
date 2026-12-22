using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What a change of a conversation works with: the change, the locked conversation, the own membership and the IDs of
/// all members, the own user among them.</summary>
public sealed record MemberScope(Change Change, Conversation Conversation, ConversationMember Me, IReadOnlyList<Guid> Members)
{
    public NexusDbContext Database => Change.Database;

    /// <summary>Messages of the conversation that the own user can see.</summary>
    public IQueryable<Message> VisibleMessages =>
        Database.Messages.Where(message => message.ConversationId == Conversation.Id && message.Sequence > Me.VisibleAfter);

    /// <summary>One more change: the conversation gets its next version, and every member hears of it after the commit.</summary>
    /// <returns>The new version.</returns>
    public long Advance()
    {
        Conversation.Version++;
        Change.TellAboutConversations(Members);
        return Conversation.Version;
    }
}

/// <summary>Membership and locking for changes of conversations, and reading database contexts, shared by
/// <see cref="Conversations"/> and <see cref="ConversationMessages"/>.</summary>
public sealed partial class ConversationAccess(Changes changes, IDbContextFactory<NexusDbContext> contexts, ILogger<ConversationAccess> logger)
{
    /// <summary>Runs work as a member: with the acting user and <paramref name="alsoLocked"/> locked, then the conversation, so the
    /// changes to one conversation happen one after another.</summary>
    /// <returns><see cref="ConversationOutcome.NotFound"/> if there is no such conversation or the user is not in it.</returns>
    public async Task<ConversationOutcome> AsMemberAsync(
        SignedInDevice device, Guid id, IEnumerable<Guid> alsoLocked, Func<MemberScope, Task<ConversationOutcome>> work,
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
            if (conversation is null)
            {
                return ConversationOutcome.NotFound;
            }

            // All memberships at once: a group has a few hundred at most, and most work needs the IDs anyway.
            List<ConversationMember> rows = await change.Database.ConversationMembers.AsTracking().Where(row => row.ConversationId == id)
                .ToListAsync(CancellationToken.None).ConfigureAwait(false);
            ConversationMember? mine = rows.Find(row => row.UserId == me);
            return mine is null
                ? ConversationOutcome.NotFound
                : await work(new MemberScope(change, conversation, mine, [.. rows.Select(row => row.UserId)])).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (outcome is not (ConversationOutcome.Done or ConversationOutcome.NotFound))
        {
            Refused(logger, outcome);
        }

        return outcome;
    }

    /// <summary>Reads with a context of its own, without a change.</summary>
    public async Task<T> ReadAsync<T>(Func<NexusDbContext, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await read(database).ConfigureAwait(false);
        }
    }

    /// <summary>A message as <paramref name="me"/> sees it, for the answer after a change.</summary>
    public Task<MessageView?> MessageAsync(Guid id, Guid me, CancellationToken cancellationToken) =>
        ReadAsync(async database =>
        {
            MessageView? message = await MessageViews.Of(database, database.Messages.Where(row => row.Id == id))
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return message is null ? null : (await MessageViews.WithReactionsAsync(database, me, [message], cancellationToken).ConfigureAwait(false))[0];
        }, cancellationToken);

    [LoggerMessage(EventId = 2020, Level = LogLevel.Information, Message = "A change to a conversation was refused: {Outcome}")]
    private static partial void Refused(ILogger logger, ConversationOutcome outcome);
}

/// <summary>Messages as members see them.</summary>
internal static class MessageViews
{
    /// <summary>Users named with each emoji of a message; the count covers all.</summary>
    public const int ReactionUsers = 10;

    public static IQueryable<MessageView> Of(NexusDbContext database, IQueryable<Message> messages) =>
        from message in messages
        join user in database.Users on message.AuthorId equals user.Id into authors
        from author in authors.DefaultIfEmpty()
        select new MessageView(
            message.Id, message.Sequence,
            author == null ? null : new Person(author.Id, author.LoginName, author.DisplayName, author.Picture),
            message.Kind, message.Text, message.CreatedAt, message.EditedAt, message.DeletedAt, message.ChangedIn, message.ThreadId,
            message.Replies, message.LastReplyAt);

    /// <summary>The messages with their reactions, as <paramref name="me"/> sees them, in one query for all.</summary>
    public static async Task<IReadOnlyList<MessageView>> WithReactionsAsync(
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

        // GroupBy keeps the order of the first row of each group: the emoji come in the order they were first put there.
        ILookup<Guid, ReactionView> reactions = rows
            .GroupBy(row => (row.MessageId, row.Emoji))
            .ToLookup(
                group => group.Key.MessageId,
                group => new ReactionView(
                    group.Key.Emoji, group.Count(), group.Any(row => row.UserId == me), [.. group.Take(ReactionUsers).Select(row => row.UserId)]));
        return [.. messages.Select(message => reactions.Contains(message.Id) ? message with { Reactions = [.. reactions[message.Id]] } : message)];
    }
}
