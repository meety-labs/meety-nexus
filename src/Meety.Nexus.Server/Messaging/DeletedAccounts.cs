using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What the conversations go through when an account is deleted. Without this the database alone would remove the
/// memberships, the reactions and the names of the authors, and no device would learn of it.</summary>
internal static class DeletedAccounts
{
    /// <summary>In the change that deletes the user, with the user locked and before the row of the user goes: the user leaves
    /// every conversation. A group whose last owner this was gets all the remaining members as owners. A conversation without
    /// members goes, with its messages, as when its last member leaves. The messages of the user stay, without a name; they and
    /// the messages with reactions of the user change, so every conversation concerned gets a new version and its members hear
    /// of it.</summary>
    /// <remarks>The members who become owners are locked too, since their memberships change: if they are not yet, the change
    /// begins again with them (<see cref="Change.RequireLocked"/>). The conversations are locked after the users, in the order of
    /// their IDs.</remarks>
    internal static async Task LeaveAllAsync(Change change, Guid user)
    {
        NexusDbContext database = change.Database;
        IQueryable<Message> concerned = database.Messages
            .Where(message => message.AuthorId == user || database.Reactions.Any(reaction => reaction.MessageId == message.Id && reaction.UserId == user));
        Guid[] ids = [.. await database.ConversationMembers.Where(member => member.UserId == user).Select(member => member.ConversationId)
            .Union(concerned.Select(message => message.ConversationId))
            .ToListAsync(CancellationToken.None).ConfigureAwait(false)];
        if (ids.Length == 0)
        {
            return;
        }

        List<Conversation> conversations = await database.Conversations
            .FromSql($"SELECT * FROM conversations WHERE id = ANY ({ids}) ORDER BY id FOR UPDATE").AsTracking()
            .ToListAsync(CancellationToken.None).ConfigureAwait(false);
        List<ConversationMember> members = await database.ConversationMembers.AsTracking().Where(member => ids.Contains(member.ConversationId))
            .ToListAsync(CancellationToken.None).ConfigureAwait(false);
        ILookup<Guid, ConversationMember> byConversation = members.ToLookup(member => member.ConversationId);
        List<ConversationMember> promoted = [.. conversations
            .Where(conversation => conversation.Kind == ConversationKind.Group && WasLastOwner(byConversation[conversation.Id], user))
            .SelectMany(conversation => byConversation[conversation.Id].Where(member => member.UserId != user))];
        change.RequireLocked([.. promoted.Select(member => member.UserId)]);

        foreach (ConversationMember member in promoted)
        {
            member.Role = MemberRole.Owner;
        }

        await database.ConversationMembers.Where(member => member.UserId == user).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        foreach (Conversation conversation in conversations)
        {
            Guid[] remaining = [.. byConversation[conversation.Id].Select(member => member.UserId).Where(id => id != user)];
            if (remaining.Length == 0)
            {
                // Nobody is left to read it.
                await database.Conversations.Where(row => row.Id == conversation.Id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            long version = new ConversationScope(change, conversation, remaining).Advance();
            await concerned.Where(message => message.ConversationId == conversation.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(message => message.ChangedIn, version), CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool WasLastOwner(IEnumerable<ConversationMember> members, Guid user) =>
        members.Any(member => member.UserId == user && member.Role == MemberRole.Owner)
        && !members.Any(member => member.UserId != user && member.Role == MemberRole.Owner);
}
