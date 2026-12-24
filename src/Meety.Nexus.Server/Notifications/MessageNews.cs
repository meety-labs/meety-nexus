using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Notifications;

/// <summary>New messages from others in one conversation, as a woken device may show them: never text, file names or
/// the name of a group.</summary>
/// <param name="Id">The conversation.</param>
/// <param name="Kind">Whether it is a direct conversation or a group.</param>
/// <param name="Sender">The display name of whoever wrote the newest of them.</param>
/// <param name="Count">How many, at most 99.</param>
public sealed record ConversationNews(Guid Id, ConversationKind Kind, string Sender, int Count);

/// <summary>A device to wake for one conversation. <c>Sequence</c>: its newest message that counts.</summary>
internal sealed record MessageWake(
    Guid DeviceId, Guid ConversationId, long Sequence, DateTimeOffset NewestAt, long ReadUpTo,
    Guid BindingId, string Provider, int Format, long Generation, string Registration);

/// <summary>Which unread messages count for push: from somebody else, not deleted, in the conversation or in a thread
/// of the own user, not older than <see cref="Window"/>.</summary>
public sealed class MessageNews(IDbContextFactory<NexusDbContext> contexts, DeviceConnections connections, TimeProvider time)
{
    /// <summary>A device is woken when it has not been connected for so long, and a message is so old.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(30);

    /// <summary>Older messages are never told about.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    public const int MaxCount = 99;

    /// <summary>Conversations in one answer.</summary>
    public const int MaxConversations = 20;

    /// <summary>What has come for the device since it was last connected, the newest conversation first.</summary>
    public async Task<IReadOnlyList<ConversationNews>> ForAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset since = Max(connections.LastConnected(device.DeviceId), now - Window);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            var counted = await (
                from member in database.ConversationMembers
                where member.UserId == me
                join message in database.Messages on member.ConversationId equals message.ConversationId
                where message.Sequence > member.ReadUpTo && message.Sequence > member.VisibleAfter
                    && message.AuthorId != me && message.DeletedAt == null && message.CreatedAt > since
                    && (message.ThreadId == null || database.Messages.Any(root => root.Id == message.ThreadId && root.AuthorId == me
                        && root.Sequence > member.VisibleAfter))
                group message by message.ConversationId into fresh
                select new { Id = fresh.Key, Count = fresh.Count(), Newest = fresh.Max(message => message.Sequence), At = fresh.Max(message => message.CreatedAt) })
                .OrderByDescending(row => row.At).Take(MaxConversations).ToListAsync(cancellationToken).ConfigureAwait(false);
            Guid[] ids = [.. counted.Select(row => row.Id)];
            long[] sequences = [.. counted.Select(row => row.Newest)];
            var newest = await (
                from message in database.Messages
                where ids.Contains(message.ConversationId) && sequences.Contains(message.Sequence)
                join conversation in database.Conversations on message.ConversationId equals conversation.Id
                join author in database.Users.IgnoreQueryFilters() on message.AuthorId equals author.Id into authors
                from author in authors.DefaultIfEmpty()
                select new { message.ConversationId, message.Sequence, conversation.Kind, Sender = author == null ? null : author.DisplayName })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. counted.Select(row => newest.Find(found => found.ConversationId == row.Id && found.Sequence == row.Newest) is { } found
                    ? new ConversationNews(row.Id, found.Kind, found.Sender ?? User.RemovedName, Math.Min(row.Count, MaxCount))
                    : null)
                .OfType<ConversationNews>()];
        }
    }

    /// <summary>For each device with a registration of a working provider, whose user wants it, and each conversation: the
    /// newest message that counts and is at least <see cref="Delay"/> old. Whether the device was connected meanwhile is
    /// for the caller to check.</summary>
    internal async Task<List<MessageWake>> CandidatesAsync(string[] providers, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset since = now - Window;
        DateTimeOffset until = now - Delay;
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            var rows = await (
                from binding in database.NotificationBindings
                where providers.Contains(binding.Provider)
                join device in database.Devices on binding.DeviceId equals device.Id
                join user in database.Users on device.UserId equals user.Id
                where user.NotifiesMessages && !user.Disabled
                join member in database.ConversationMembers on user.Id equals member.UserId
                join message in database.Messages on member.ConversationId equals message.ConversationId
                where message.Sequence > member.ReadUpTo && message.Sequence > member.VisibleAfter
                    && message.AuthorId != user.Id && message.DeletedAt == null && message.CreatedAt > since && message.CreatedAt <= until
                    && (message.ThreadId == null || database.Messages.Any(root => root.Id == message.ThreadId && root.AuthorId == user.Id
                        && root.Sequence > member.VisibleAfter))
                group message by new
                {
                    DeviceId = device.Id,
                    member.ConversationId,
                    member.ReadUpTo,
                    BindingId = binding.Id,
                    binding.Provider,
                    binding.Format,
                    binding.Generation,
                    binding.Registration,
                } into fresh
                select new
                {
                    fresh.Key.DeviceId,
                    fresh.Key.ConversationId,
                    Sequence = fresh.Max(message => message.Sequence),
                    CreatedAt = fresh.Max(message => message.CreatedAt),
                    fresh.Key.ReadUpTo,
                    fresh.Key.BindingId,
                    fresh.Key.Provider,
                    fresh.Key.Format,
                    fresh.Key.Generation,
                    fresh.Key.Registration,
                }).ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. rows.Select(row => new MessageWake(
                row.DeviceId, row.ConversationId, row.Sequence, row.CreatedAt, row.ReadUpTo, row.BindingId, row.Provider, row.Format, row.Generation, row.Registration))];
        }
    }

    private static DateTimeOffset Max(DateTimeOffset one, DateTimeOffset other) => one > other ? one : other;
}
