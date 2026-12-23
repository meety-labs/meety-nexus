using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Messages as members see them.</summary>
internal static class MessageViews
{
    /// <summary>Users named with each emoji of a message; the count covers all.</summary>
    public const int ReactionUsers = 10;

    public static IQueryable<MessageView> Of(NexusDbContext database, IQueryable<Message> messages) =>
        from message in messages
        join user in database.Users.IgnoreQueryFilters() on message.AuthorId equals user.Id into authors
        from author in authors.DefaultIfEmpty()
        select new MessageView(
            message.Id, message.Sequence,
            author == null ? null : new Person(author.Id, author.LoginName, author.DisplayName, author.Picture, author.RemovedAt != null),
            message.Kind, message.Text, message.CreatedAt, message.EditedAt, message.DeletedAt, message.ChangedIn, message.ThreadId,
            message.Replies, message.LastReplyAt, message.ContentRevision);

    /// <summary>The messages with their reactions, as <paramref name="me"/> sees them, and their files: one query for each,
    /// for all the messages. Deleted messages have neither.</summary>
    public static async Task<IReadOnlyList<MessageView>> CompleteAsync(
        NexusDbContext database, Guid me, IReadOnlyList<MessageView> messages, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. messages.Where(message => message.DeletedAt is null).Select(message => message.Id)];
        if (ids.Length == 0)
        {
            return messages;
        }

        ILookup<Guid, ReactionView> reactions = await ReactionsAsync(database, me, ids, cancellationToken).ConfigureAwait(false);
        ILookup<Guid, AttachmentView> files = await AttachmentsAsync(database, ids, cancellationToken).ConfigureAwait(false);
        if (reactions.Count == 0 && files.Count == 0)
        {
            return messages;
        }

        return [.. messages.Select(message => message with
        {
            Reactions = reactions.Contains(message.Id) ? [.. reactions[message.Id]] : message.Reactions,
            Attachments = files.Contains(message.Id) ? [.. files[message.Id]] : message.Attachments,
        })];
    }

    private static async Task<ILookup<Guid, ReactionView>> ReactionsAsync(
        NexusDbContext database, Guid me, Guid[] ids, CancellationToken cancellationToken)
    {
        var rows = await database.Reactions.Where(row => ids.Contains(row.MessageId))
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.UserId)
            .Select(row => new { row.MessageId, row.UserId, row.Emoji })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // GroupBy keeps the order of the first row of each group: the emoji come in the order they were first put there.
        return rows
            .GroupBy(row => (row.MessageId, row.Emoji))
            .ToLookup(
                group => group.Key.MessageId,
                group => new ReactionView(
                    group.Key.Emoji, group.Count(), group.Any(row => row.UserId == me), [.. group.Take(ReactionUsers).Select(row => row.UserId)]));
    }

    /// <summary>Lost files too: members see that something was there.</summary>
    private static async Task<ILookup<Guid, AttachmentView>> AttachmentsAsync(NexusDbContext database, Guid[] ids, CancellationToken cancellationToken)
    {
        var rows = await database.Attachments
            .Where(file => file.MessageId != null && ids.Contains(file.MessageId.Value)
                && (file.State == AttachmentState.Ready || file.State == AttachmentState.Lost))
            .OrderBy(file => file.Id) // Version 7: in the order of the uploads.
            .Select(file => new
            {
                MessageId = file.MessageId!.Value,
                View = new AttachmentView(file.Id, file.Name, file.ContentType, file.Size, file.Width, file.Height, file.State == AttachmentState.Ready),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToLookup(row => row.MessageId, row => row.View);
    }
}
