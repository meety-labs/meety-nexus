using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>What the conversations go through when an account is deleted. The account stays as a row without anything
/// personal, so its messages and reactions keep their author; it leaves its groups, and stays the other person of its direct
/// conversations, which can then be read but not written in.</summary>
internal static class DeletedAccounts
{
    /// <summary>In the change that deletes the user, with the user locked and before the row is emptied: the user leaves every
    /// group, and a group whose last owner this was gets all the remaining members as owners. A conversation without anybody
    /// left who is not deleted goes, with its messages, as when its last member leaves. The messages and reactions of the user
    /// stay, now with the name of a deleted account, so every conversation concerned gets a new version and its members hear of
    /// it.</summary>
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

        Guid[] groups = [.. conversations.Where(conversation => conversation.Kind == ConversationKind.Group).Select(conversation => conversation.Id)];
        await database.ConversationMembers.Where(member => member.UserId == user && groups.Contains(member.ConversationId))
            .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        Guid[] others = [.. members.Select(member => member.UserId).Where(id => id != user).Distinct()];
        HashSet<Guid> present = [.. await database.Users.Where(row => others.Contains(row.Id)).Select(row => row.Id)
            .ToListAsync(CancellationToken.None).ConfigureAwait(false)];
        foreach (Conversation conversation in conversations)
        {
            Guid[] remaining = [.. byConversation[conversation.Id].Select(member => member.UserId).Where(present.Contains)];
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

    /// <summary>Whether the other person of this direct conversation was deleted.</summary>
    internal static Task<bool> HasRemovedPartnerAsync(MemberScope scope) =>
        scope.Conversation.Kind != ConversationKind.Direct
            ? Task.FromResult(false)
            : scope.Database.ConversationMembers.AnyAsync(
                member => member.ConversationId == scope.Conversation.Id && member.UserId != scope.Me.UserId
                    && !scope.Database.Users.Any(user => user.Id == member.UserId),
                CancellationToken.None);

    private static bool WasLastOwner(IEnumerable<ConversationMember> members, Guid user) =>
        members.Any(member => member.UserId == user && member.Role == MemberRole.Owner)
        && !members.Any(member => member.UserId != user && member.Role == MemberRole.Owner);
}
