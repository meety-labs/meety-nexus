using System.Data;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>The messages of conversations, their threads and reactions, and notices of typing. Only members read and write
/// them; to everybody else the conversation does not exist. Every change raises the version of the conversation and sets
/// <see cref="Message.ChangedIn"/> of what it changed, so clients catch up with <see cref="ChangesAsync"/>.</summary>
public sealed partial class ConversationMessages(
    ConversationAccess access, Attachments attachments, IEnumerable<ITypingNotices> typing, ILogger<ConversationMessages> logger)
{
    public const int PageSize = 50;
    public const int MaxPageSize = 100;

    /// <summary>Changes in one answer unless the client asks for fewer; with more it loads the newest page anew.</summary>
    public const int MaxChanges = 200;

    /// <summary>The newest page of the messages of the conversation, or the page before a sequence; replies are in
    /// <see cref="RepliesAsync"/>.</summary>
    /// <returns><see cref="ConversationOutcome.NotFound"/> if the own user is not a member.</returns>
    public Task<(ConversationOutcome Outcome, MessagePage? Page)> HistoryAsync(
        SignedInDevice device, Guid id, long? before, int? limit, CancellationToken cancellationToken) =>
        PageAsync(device, id, null, before, limit, cancellationToken);

    /// <summary>The newest replies of a thread, or those before a sequence, with the message of the thread as it is now.</summary>
    /// <returns><see cref="ConversationOutcome.NotFound"/> if the own user is not a member,
    /// <see cref="ConversationOutcome.MessageNotFound"/> if the thread is not a visible message of the conversation.</returns>
    public Task<(ConversationOutcome Outcome, MessagePage? Page)> RepliesAsync(
        SignedInDevice device, Guid id, Guid root, long? before, int? limit, CancellationToken cancellationToken) =>
        PageAsync(device, id, root, before, limit, cancellationToken);

    /// <summary>Every message, reply or not, that changed after <paramref name="after"/>, at most <paramref name="limit"/>,
    /// never part of a version: what changed in one version comes in one answer. A floor or a version that does not fit
    /// any more, and a version with more changes than fit, are a reset.</summary>
    /// <returns><see cref="ConversationOutcome.NotFound"/> if the own user is not a member.</returns>
    public Task<(ConversationOutcome Outcome, ChangePage? Page)> ChangesAsync(
        SignedInDevice device, Guid id, MessagePosition after, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        int most = Math.Clamp(limit ?? MaxChanges, 1, MaxChanges);
        return access.ReadAsync<(ConversationOutcome, ChangePage?)>(async database =>
        {
            await using var transaction = (await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
                .ConfigureAwait(false)).ConfigureAwait(false);
            if (await ViewAsync(database, id, me, cancellationToken).ConfigureAwait(false) is not { } view)
            {
                return (ConversationOutcome.NotFound, null);
            }

            MessagePosition now = new(view.Version, view.VisibleAfter);
            ChangePage reset = new([], now, HasMore: false, Reset: true, view.VisibleAfter);
            if (after.Floor != view.VisibleAfter || after.Version > view.Version)
            {
                return (ConversationOutcome.Done, reset);
            }

            List<MessageView> changed = await MessageViews.Of(database, MessageVisibility.Visible(database, id, view.VisibleAfter)
                    .Where(message => message.ChangedIn > after.Version)
                    .OrderBy(message => message.ChangedIn).ThenBy(message => message.Sequence).Take(most + 1))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (changed.Count <= most)
            {
                return (ConversationOutcome.Done, new ChangePage(
                    await MessageViews.CompleteAsync(database, me, changed, cancellationToken).ConfigureAwait(false), now, false, false, view.VisibleAfter));
            }

            // The version of the first change left out goes on in the next answer, whole.
            List<MessageView> whole = [.. changed.Take(most).Where(message => message.ChangedIn < changed[most].ChangedIn)];
            return whole.Count == 0
                ? (ConversationOutcome.Done, reset)
                : (ConversationOutcome.Done, new ChangePage(
                    await MessageViews.CompleteAsync(database, me, whole, cancellationToken).ConfigureAwait(false),
                    new MessagePosition(whole[^1].ChangedIn, view.VisibleAfter), HasMore: true, Reset: false, view.VisibleAfter));
        }, cancellationToken);
    }

    private Task<(ConversationOutcome Outcome, MessagePage? Page)> PageAsync(
        SignedInDevice device, Guid id, Guid? thread, long? before, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        int size = Math.Clamp(limit ?? PageSize, 1, MaxPageSize);
        return access.ReadAsync<(ConversationOutcome, MessagePage?)>(async database =>
        {
            // One snapshot: the position and the messages belong together.
            await using var transaction = (await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
                .ConfigureAwait(false)).ConfigureAwait(false);
            if (await ViewAsync(database, id, me, cancellationToken).ConfigureAwait(false) is not { } view)
            {
                return (ConversationOutcome.NotFound, null);
            }

            IQueryable<Message> visible = database.Messages.Where(message => message.ConversationId == id && message.Sequence > view.VisibleAfter);
            MessageView? rootView = null;
            if (thread is { } root)
            {
                rootView = (await MessageViews.Of(database, visible.Where(message => message.Id == root && message.ThreadId == null))
                    .ToListAsync(cancellationToken).ConfigureAwait(false)).SingleOrDefault();
                if (rootView is null)
                {
                    return (ConversationOutcome.MessageNotFound, null);
                }

                rootView = (await MessageViews.CompleteAsync(database, me, [rootView], cancellationToken).ConfigureAwait(false)).Single();
                visible = visible.Where(message => message.ThreadId == root);
            }
            else
            {
                visible = visible.Where(message => message.ThreadId == null);
            }

            if (before is { } sequence)
            {
                visible = visible.Where(message => message.Sequence < sequence);
            }

            // One more than asked for tells whether there are older ones.
            List<MessageView> page = await MessageViews.Of(database, visible.OrderByDescending(message => message.Sequence).Take(size + 1))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return (ConversationOutcome.Done, new MessagePage(
                await MessageViews.CompleteAsync(database, me, [.. page.Take(size).OrderBy(message => message.Sequence)], cancellationToken)
                    .ConfigureAwait(false),
                Complete: page.Count <= size, new MessagePosition(view.Version, view.VisibleAfter), rootView));
        }, cancellationToken);
    }

    private static Task<View?> ViewAsync(NexusDbContext database, Guid id, Guid me, CancellationToken cancellationToken) => (
        from member in database.ConversationMembers
        where member.ConversationId == id && member.UserId == me
        join conversation in database.Conversations on member.ConversationId equals conversation.Id
        select new View(member.VisibleAfter, conversation.Version))
        .FirstOrDefaultAsync(cancellationToken);

    private sealed record View(long VisibleAfter, long Version);

    /// <summary>Repeating the request ID with the same conversation, thread, text and files returns the message as it is now,
    /// also after an edit and as deleted after a deletion, and does not count as another one; with anything else it is
    /// <see cref="ConversationOutcome.RequestIdReused"/>. A message gone before the answer is
    /// <see cref="ConversationOutcome.MessageNotFound"/>. With <paramref name="thread"/> it is a
    /// reply to that message: it does not move the conversation up and does not count as unread, and the message shows how
    /// many replies it has. The files are own uploads in this conversation that were not sent yet; with files the text may be
    /// empty.</summary>
    public async Task<(ConversationOutcome Outcome, MessageView? Message)> SendAsync(
        SignedInDevice device, Guid id, Guid? thread, Guid requestId, string text, IReadOnlyCollection<Guid> files,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(files);
        Guid me = device.User.Id;
        Guid? sent = null;
        bool repeated = false;
        ConversationOutcome outcome = await access.AsMemberAsync(device, id, [], async scope =>
        {
            Message? known = await scope.Database.Messages
                .FirstOrDefaultAsync(row => row.AuthorId == me && row.RequestId == requestId, CancellationToken.None).ConfigureAwait(false);
            if (known is not null)
            {
                sent = known.Id;
                repeated = true;
                return await RepeatedAsync(scope, known, thread, text, files, Fingerprint(id, thread, text, files)).ConfigureAwait(false);
            }

            if (await DeletedAccounts.HasRemovedPartnerAsync(scope).ConfigureAwait(false))
            {
                return ConversationOutcome.PersonRemoved;
            }

            Message? root = null;
            if (thread is { } rootId)
            {
                root = await scope.VisibleMessages.AsTracking().FirstOrDefaultAsync(row => row.Id == rootId, CancellationToken.None).ConfigureAwait(false);
                if (root is null)
                {
                    return ConversationOutcome.MessageNotFound;
                }

                if (root.ThreadId is not null)
                {
                    return ConversationOutcome.NestedThread;
                }
            }

            // Changes are saved whatever the outcome: the files are checked before anything else changes.
            Guid messageId = Guid.CreateVersion7();
            ConversationOutcome attached = await attachments.AttachAsync(scope, messageId, files).ConfigureAwait(false);
            if (attached != ConversationOutcome.Done)
            {
                return attached;
            }

            Conversation conversation = scope.Conversation;
            conversation.LastSequence++;
            long version = scope.Advance();
            if (root is null)
            {
                conversation.ActiveAt = scope.Change.Now;
            }
            else
            {
                root.Replies++;
                root.LastReplyAt = scope.Change.Now;
                root.ChangedIn = version;
            }

            Message message = new()
            {
                Id = messageId,
                ConversationId = id,
                Sequence = conversation.LastSequence,
                AuthorId = me,
                RequestId = requestId,
                RequestHash = Fingerprint(id, thread, text, files),
                Kind = MessageKind.Text,
                Text = text,
                CreatedAt = scope.Change.Now,
                ChangedIn = version,
                ThreadId = thread,
            };
            scope.Database.Messages.Add(message);
            if (root is null)
            {
                // Whoever writes in the conversation has read it. A reply says nothing about the conversation.
                scope.Me.ReadUpTo = conversation.LastSequence;
            }

            sent = message.Id;
            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        if (outcome != ConversationOutcome.Done || sent is not { } sentId)
        {
            return (outcome, null);
        }

        if (!repeated)
        {
            Metrics.MessagesSent.Add(1);
        }

        return await ReadBackAsync(sentId, me, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Authors change the text of their own messages, as long as they are members. A deleted message cannot be
    /// changed.</summary>
    /// <summary>Changes the text of an own message, and with <paramref name="files"/> its files: those left out go, new own uploads
    /// join it. The text may be empty while the message has files.</summary>
    /// <param name="device">Of the author.</param>
    /// <param name="id">The conversation.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="text">Cleaned; empty only for a message with files.</param>
    /// <param name="files">All files of the message afterwards; <c>null</c> leaves them as they are.</param>
    /// <param name="expected">The <see cref="Message.ContentRevision"/> that the edit began from.</param>
    /// <param name="cancellationToken">Until the change begins.</param>
    /// <returns><see cref="ConversationOutcome.EditConflict"/> with the message as it is now if it was changed since.</returns>
    public async Task<(ConversationOutcome Outcome, MessageView? Message)> EditAsync(
        SignedInDevice device, Guid id, Guid messageId, string text, IReadOnlyCollection<Guid>? files, long expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ConversationOutcome outcome = await OwnMessageAsync(device, id, messageId, async (scope, message) =>
        {
            if (message.DeletedAt is not null)
            {
                return ConversationOutcome.MessageNotFound; // Nothing left to edit.
            }

            if (await DeletedAccounts.HasRemovedPartnerAsync(scope).ConfigureAwait(false))
            {
                return ConversationOutcome.PersonRemoved; // Read-only, as for new messages.
            }

            if (message.ContentRevision != expected)
            {
                return ConversationOutcome.EditConflict;
            }

            // Changes are saved whatever the outcome: everything is checked before anything changes.
            List<Guid> current = await Attachments.OfMessageAsync(scope, messageId).ConfigureAwait(false);
            if (text.Length == 0 && (files ?? current).Count == 0)
            {
                return ConversationOutcome.EmptyMessage;
            }

            bool filesChanged = false;
            if (files is not null)
            {
                (ConversationOutcome replaced, filesChanged) = await attachments.ReplaceAsync(scope, messageId, current, files).ConfigureAwait(false);
                if (replaced != ConversationOutcome.Done)
                {
                    return replaced;
                }
            }

            if (message.Text != text || filesChanged)
            {
                message.Text = text;
                message.EditedAt = scope.Change.Now;
                message.ChangedIn = scope.Advance();
                message.ContentRevision++;
            }

            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        return outcome is ConversationOutcome.Done or ConversationOutcome.EditConflict
            && await ReadBackAsync(messageId, device.User.Id, cancellationToken).ConfigureAwait(false) is (ConversationOutcome.Done, { } current)
            ? (outcome, current)
            : (outcome == ConversationOutcome.EditConflict ? ConversationOutcome.MessageNotFound : outcome, null);
    }

    /// <summary>What a send asked for, whatever became of the message since.</summary>
    internal static byte[] Fingerprint(Guid conversation, Guid? thread, string text, IReadOnlyCollection<Guid> files)
    {
        string named = string.Join(',', files.Distinct().Order().Select(file => file.ToString("N")));
        return System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{conversation:N}\n{thread?.ToString("N")}\n{named}\n{text}"));
    }

    /// <summary>The same send as before, or another wish with an ID that is taken. Messages from before fingerprints are
    /// compared as they are now.</summary>
    private static async Task<ConversationOutcome> RepeatedAsync(
        MemberScope scope, Message known, Guid? thread, string text, IReadOnlyCollection<Guid> files, byte[] fingerprint)
    {
        if (known.ConversationId != scope.Conversation.Id
            || (known.RequestHash is { } sent ? !sent.AsSpan().SequenceEqual(fingerprint) : known.ThreadId != thread))
        {
            return ConversationOutcome.RequestIdReused;
        }

        // Cleared since, or in a thread that is: as gone as a deleted message, and still not sent twice.
        if (!await scope.VisibleMessages.AnyAsync(row => row.Id == known.Id, CancellationToken.None).ConfigureAwait(false))
        {
            return ConversationOutcome.MessageNotFound;
        }

        if (known.RequestHash is not null)
        {
            return ConversationOutcome.Done;
        }

        if (known.DeletedAt is not null)
        {
            return ConversationOutcome.MessageNotFound;
        }

        if (known.EditedAt is not null || known.Text != text)
        {
            return ConversationOutcome.RequestIdReused;
        }

        List<Guid> current = await Attachments.OfMessageAsync(scope, known.Id).ConfigureAwait(false);
        return current.Count == files.Count && current.All(files.Contains) ? ConversationOutcome.Done : ConversationOutcome.RequestIdReused;
    }

    /// <summary>The message as the answer shows it. It can be gone by then: deleted with its conversation, say.</summary>
    private async Task<(ConversationOutcome Outcome, MessageView? Message)> ReadBackAsync(Guid messageId, Guid me, CancellationToken cancellationToken) =>
        await access.MessageAsync(messageId, me, cancellationToken).ConfigureAwait(false) is { } message
            ? (ConversationOutcome.Done, message)
            : (ConversationOutcome.MessageNotFound, null);

    /// <summary>The message keeps its place without its text, its reactions and its files; a reply no longer counts in its
    /// thread. Repeating it changes nothing.</summary>
    public Task<ConversationOutcome> DeleteAsync(SignedInDevice device, Guid id, Guid messageId, CancellationToken cancellationToken) =>
        OwnMessageAsync(device, id, messageId, async (scope, message) =>
        {
            if (message.DeletedAt is not null)
            {
                return ConversationOutcome.Done;
            }

            message.Text = null;
            message.EditedAt = null;
            message.DeletedAt = scope.Change.Now;
            message.ChangedIn = scope.Advance();
            message.ContentRevision++;
            await scope.Database.Reactions.Where(row => row.MessageId == message.Id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await Attachments.DetachAllAsync(scope, message.Id).ConfigureAwait(false);
            if (message.ThreadId is { } rootId)
            {
                Message root = await scope.Database.Messages.AsTracking().FirstAsync(row => row.Id == rootId, CancellationToken.None)
                    .ConfigureAwait(false);
                root.Replies = Math.Max(0, root.Replies - 1);
                // The deletion is not saved yet, so the database still has the reply: leave it out by its ID.
                root.LastReplyAt = await scope.Database.Messages
                    .Where(row => row.ThreadId == rootId && row.DeletedAt == null && row.Id != message.Id)
                    .MaxAsync(row => (DateTimeOffset?)row.CreatedAt, CancellationToken.None).ConfigureAwait(false);
                root.ChangedIn = message.ChangedIn;
            }

            return ConversationOutcome.Done;
        }, cancellationToken);

    /// <summary>Puts an emoji on a visible message that is not deleted, or takes it away; each member puts each emoji once.
    /// Repeating it changes nothing. A change counts as a change of the message, so the other members catch up with it.</summary>
    public async Task<(ConversationOutcome Outcome, MessageView? Message)> ReactAsync(
        SignedInDevice device, Guid id, Guid messageId, string emoji, bool on, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        ConversationOutcome outcome = await access.AsMemberAsync(device, id, [], async scope =>
        {
            Message? message = await scope.VisibleMessages.AsTracking()
                .FirstOrDefaultAsync(row => row.Id == messageId && row.DeletedAt == null, CancellationToken.None).ConfigureAwait(false);
            if (message is null)
            {
                return ConversationOutcome.MessageNotFound;
            }

            if (await DeletedAccounts.HasRemovedPartnerAsync(scope).ConfigureAwait(false))
            {
                return ConversationOutcome.PersonRemoved; // Read-only, as for new messages.
            }

            NexusDbContext database = scope.Database;
            Reaction? known = await database.Reactions.AsTracking()
                .FirstOrDefaultAsync(row => row.MessageId == messageId && row.UserId == me && row.Emoji == emoji, CancellationToken.None)
                .ConfigureAwait(false);
            if (on == (known is not null))
            {
                return ConversationOutcome.Done;
            }

            if (known is not null)
            {
                database.Reactions.Remove(known);
            }
            else
            {
                // At most MaxKinds short strings: one query tells both whether it is new and whether there is room.
                List<string> kinds = await database.Reactions.Where(row => row.MessageId == messageId).Select(row => row.Emoji).Distinct()
                    .ToListAsync(CancellationToken.None).ConfigureAwait(false);
                if (!kinds.Contains(emoji) && kinds.Count >= Reaction.MaxKinds)
                {
                    return ConversationOutcome.TooManyReactions;
                }

                database.Reactions.Add(new Reaction { MessageId = messageId, UserId = me, Emoji = emoji, CreatedAt = scope.Change.Now });
            }

            message.ChangedIn = scope.Advance();
            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        return outcome == ConversationOutcome.Done
            ? (outcome, await access.MessageAsync(messageId, me, cancellationToken).ConfigureAwait(false))
            : (outcome, null);
    }

    /// <summary>Tells the other members that the own user is typing, in the conversation or in a thread of a message that the
    /// user can see. Nothing is saved; the notice says "now" and is repeated while the user types.</summary>
    public Task<ConversationOutcome> TypingAsync(SignedInDevice device, Guid id, Guid? thread, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return access.ReadAsync(async database =>
        {
            List<ConversationMember> members = await database.ConversationMembers.Where(row => row.ConversationId == id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (members.Find(row => row.UserId == me) is not { } own)
            {
                return ConversationOutcome.NotFound;
            }

            if (thread is { } root && !await database.Messages
                .AnyAsync(row => row.Id == root && row.ConversationId == id && row.ThreadId == null && row.Sequence > own.VisibleAfter, cancellationToken)
                .ConfigureAwait(false))
            {
                return ConversationOutcome.MessageNotFound;
            }

            Guid[] others = [.. members.Where(row => row.UserId != me).Select(row => row.UserId)];
            foreach (ITypingNotices notices in typing)
            {
                try
                {
                    notices.Typing(id, me, thread, others);
                }
#pragma warning disable CA1031 // A notice that does not arrive changes nothing.
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    TypingNotTold(logger, exception);
                }
            }

            return ConversationOutcome.Done;
        }, cancellationToken);
    }

    /// <summary>Changes a message of the own user that the own user can see.</summary>
    private Task<ConversationOutcome> OwnMessageAsync(
        SignedInDevice device, Guid id, Guid messageId, Func<MemberScope, Message, Task<ConversationOutcome>> change,
        CancellationToken cancellationToken) =>
        access.AsMemberAsync(device, id, [], async scope =>
        {
            Message? message = await scope.VisibleMessages.AsTracking().FirstOrDefaultAsync(row => row.Id == messageId, CancellationToken.None)
                .ConfigureAwait(false);
            return message is null ? ConversationOutcome.MessageNotFound
                : message.AuthorId != scope.Me.UserId ? ConversationOutcome.NotTheAuthor
                : await change(scope, message).ConfigureAwait(false);
        }, cancellationToken);

    [LoggerMessage(EventId = 2021, Level = LogLevel.Warning, Message = "A notice of typing could not be passed on")]
    private static partial void TypingNotTold(ILogger logger, Exception exception);
}
