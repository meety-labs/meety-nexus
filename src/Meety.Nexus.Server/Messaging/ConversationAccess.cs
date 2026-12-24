using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What a change of a conversation works with: the change, the locked conversation and the IDs of all members.</summary>
public record ConversationScope(Change Change, Conversation Conversation, IReadOnlyList<Guid> Members)
{
    public NexusDbContext Database => Change.Database;

    /// <summary>One more change: the conversation gets its next version, and every member hears of it after the commit.</summary>
    /// <returns>The new version.</returns>
    public long Advance()
    {
        Conversation.Version++;
        Change.TellAboutConversation(Conversation.Id, Members);
        return Conversation.Version;
    }
}

/// <summary>A change by a member: also the own membership, which is among the members.</summary>
public sealed record MemberScope(Change Change, Conversation Conversation, ConversationMember Me, IReadOnlyList<Guid> Members)
    : ConversationScope(Change, Conversation, Members)
{
    /// <summary>Messages of the conversation that the own user can see.</summary>
    /// <summary>After the own history floor; a reply only while the message of its thread is too.</summary>
    public IQueryable<Message> VisibleMessages => MessageVisibility.Visible(Database, Conversation.Id, Me.VisibleAfter);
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
            Conversation? conversation = await LockAsync(change, id).ConfigureAwait(false);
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

    /// <summary>Runs work that no member asked for, such as housekeeping, with the conversation locked as for a member.</summary>
    /// <returns><c>false</c> if there is no such conversation.</returns>
    public Task<bool> AsSystemAsync(Guid id, Func<ConversationScope, Task> work, CancellationToken cancellationToken) =>
        changes.RunAsync([], async change =>
        {
            Conversation? conversation = await LockAsync(change, id).ConfigureAwait(false);
            if (conversation is null)
            {
                return false;
            }

            List<Guid> members = await change.Database.ConversationMembers.Where(row => row.ConversationId == id).Select(row => row.UserId)
                .ToListAsync(CancellationToken.None).ConfigureAwait(false);
            await work(new ConversationScope(change, conversation, members)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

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
            return message is null ? null : (await MessageViews.CompleteAsync(database, me, [message], cancellationToken).ConfigureAwait(false))[0];
        }, cancellationToken);

    /// <summary>The row of the conversation is the lock for everything in it, taken after the rows of users.</summary>
    private static Task<Conversation?> LockAsync(Change change, Guid id) =>
        change.Database.Conversations.FromSql($"SELECT * FROM conversations WHERE id = {id} FOR UPDATE").AsTracking()
            .FirstOrDefaultAsync(CancellationToken.None);

    [LoggerMessage(EventId = 2020, Level = LogLevel.Information, Message = "A change to a conversation was refused: {Outcome}")]
    private static partial void Refused(ILogger logger, ConversationOutcome outcome);
}
