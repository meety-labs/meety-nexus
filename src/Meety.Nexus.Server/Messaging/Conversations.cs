using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Private conversations between users: the list, groups and their members, and what has been read. Every request
/// checks the membership of the own user on the server, and a non-member learns nothing, not even whether the conversation
/// exists. The messages are in <see cref="ConversationMessages"/>.</summary>
public sealed partial class Conversations(
    Changes changes, ConversationAccess access, IOptions<MessagingOptions> options, ILogger<Conversations> logger)
{
    public const int UnreadCap = 99;
    public const int ListSize = 50;

    /// <summary>Others named in a line of the list.</summary>
    private const int NamedOthers = 3;

    public bool IsOn => options.Value.Enabled;

    /// <summary>The conversations of the own user, the most recently active first. To continue, <c>before</c> is the
    /// <c>ActiveAt</c> and ID of the last one so far.</summary>
    public Task<IReadOnlyList<ConversationSummary>> ListAsync(
        SignedInDevice device, (DateTimeOffset ActiveAt, Guid Id)? before, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return access.ReadAsync<IReadOnlyList<ConversationSummary>>(async database =>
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
                        join user in database.Users.IgnoreQueryFilters() on other.UserId equals user.Id
                        orderby other.JoinedAt, user.Id
                        select new Person(user.Id, user.LoginName, user.DisplayName, user.Picture, user.RemovedAt != null)).Take(NamedOthers).ToList(),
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

            // The newest messages in a second query, with their authors and reactions, as everywhere else.
            Guid[] lastIds = [.. rows.Select(row => row.Last).Where(id => id != Guid.Empty)];
            List<MessageView> lastViews = await MessageViews.Of(database, database.Messages.Where(message => lastIds.Contains(message.Id)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            Dictionary<Guid, MessageView> last = (await MessageViews.CompleteAsync(database, me, lastViews, cancellationToken).ConfigureAwait(false))
                .ToDictionary(message => message.Id);
            return [.. rows
                .OrderByDescending(row => row.Conversation.ActiveAt).ThenByDescending(row => row.Conversation.Id)
                .Select(row => new ConversationSummary(
                    row.Conversation.Id, row.Conversation.Kind, row.Conversation.Name, row.Others, row.Members, row.Member.Role,
                    last.GetValueOrDefault(row.Last), row.Unread, row.Member.ReadUpTo, row.Conversation.Version, row.Conversation.ActiveAt))];
        }, cancellationToken);
    }

    /// <returns><c>null</c> if the own user is not a member.</returns>
    public Task<ConversationDetails?> GetAsync(SignedInDevice device, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return access.ReadAsync(async database =>
        {
            var found = await (
                from member in database.ConversationMembers
                where member.ConversationId == id && member.UserId == me
                join row in database.Conversations on member.ConversationId equals row.Id
                select new { Member = member, Conversation = row })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                return null;
            }

            List<MemberView> members = await (
                from member in database.ConversationMembers
                where member.ConversationId == id
                join user in database.Users.IgnoreQueryFilters() on member.UserId equals user.Id
                orderby member.JoinedAt, user.Id
                select new MemberView(new Person(user.Id, user.LoginName, user.DisplayName, user.Picture, user.RemovedAt != null), member.Role, member.JoinedAt))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            (Conversation conversation, ConversationMember own) = (found.Conversation, found.Member);
            return new ConversationDetails(
                conversation.Id, conversation.Kind, conversation.Name, conversation.History, own.Role, members, own.VisibleAfter,
                own.ReadUpTo, conversation.LastSequence, conversation.Version, conversation.CreatedAt);
        }, cancellationToken);
    }

    /// <summary>Opens the conversation with another user; there is one per pair.</summary>
    /// <returns>Its ID, and whether it is new.</returns>
    public async Task<(ConversationOutcome Outcome, Guid Id, bool Created)> OpenDirectAsync(
        SignedInDevice device, Guid other, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        if (other == me)
        {
            return (ConversationOutcome.UserNotFound, Guid.Empty, false);
        }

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

                    if (!await FindableAsync(change.Database, [other]).ConfigureAwait(false))
                    {
                        return (ConversationOutcome.UserNotFound, Guid.Empty, false);
                    }

                    Guid id = Create(change, ConversationKind.Direct, name: null, HistoryRule.All, pair, [(me, MemberRole.Member), (other, MemberRole.Member)]);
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

        if (others.Contains(me))
        {
            return (ConversationOutcome.UserNotFound, Guid.Empty);
        }

        return await changes.RunAsync([me, .. others], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (!await FindableAsync(change.Database, others).ConfigureAwait(false))
            {
                return (ConversationOutcome.UserNotFound, Guid.Empty);
            }

            Guid id = Create(change, ConversationKind.Group, name, history, pair: null,
                [(me, MemberRole.Owner), .. others.Select(user => (user, MemberRole.Member))]);
            return (ConversationOutcome.Done, id);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Name and history rule of a group; <c>null</c> leaves one as it is. An empty name removes it.</summary>
    public Task<ConversationOutcome> ChangeAsync(
        SignedInDevice device, Guid id, string? name, HistoryRule? history, CancellationToken cancellationToken) =>
        access.AsMemberAsync(device, id, [], scope =>
        {
            if (OwnerOfGroup(scope) is { } refused)
            {
                return Task.FromResult(refused);
            }

            if (name is not null)
            {
                scope.Conversation.Name = name.Length == 0 ? null : name;
            }

            scope.Conversation.History = history ?? scope.Conversation.History;
            scope.Advance();
            return Task.FromResult(ConversationOutcome.Done);
        }, cancellationToken);

    /// <summary>Owners add users. Who is a member already stays as they are. The users are locked, since their memberships are
    /// written.</summary>
    public Task<ConversationOutcome> AddMembersAsync(SignedInDevice device, Guid id, IReadOnlyCollection<Guid> users, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        Guid[] added = [.. users.Distinct()];
        return access.AsMemberAsync(device, id, added, async scope =>
        {
            if (OwnerOfGroup(scope) is { } refused)
            {
                return refused;
            }

            Guid[] joining = [.. added.Except(scope.Members)];
            if (joining.Length == 0)
            {
                return ConversationOutcome.Done;
            }

            if (!await FindableAsync(scope.Database, joining).ConfigureAwait(false))
            {
                return ConversationOutcome.UserNotFound;
            }

            if (scope.Members.Count + joining.Length > options.Value.MaxMembers)
            {
                return ConversationOutcome.TooManyMembers;
            }

            Conversation conversation = scope.Conversation;
            long visibleAfter = conversation.History == HistoryRule.All ? 0 : conversation.LastSequence;
            foreach (Guid user in joining)
            {
                scope.Database.ConversationMembers.Add(Membership(id, user, MemberRole.Member, scope.Change.Now, visibleAfter));
            }

            scope.Advance();
            scope.Change.TellAboutConversation(id, joining);
            return ConversationOutcome.Done;
        }, cancellationToken);
    }

    /// <summary>Owners remove members; everybody can remove themselves. When the last owner goes, the member who has been in
    /// it longest becomes owner; when the last member goes, so does the conversation. Removing somebody who is not a member
    /// changes nothing. The removed user is locked, since their membership is deleted.</summary>
    public Task<ConversationOutcome> RemoveMemberAsync(SignedInDevice device, Guid id, Guid user, CancellationToken cancellationToken) =>
        access.AsMemberAsync(device, id, [user], async scope =>
        {
            if (scope.Conversation.Kind == ConversationKind.Direct)
            {
                return ConversationOutcome.Direct;
            }

            if (user != scope.Me.UserId && scope.Me.Role != MemberRole.Owner)
            {
                return ConversationOutcome.OwnersOnly;
            }

            if (!scope.Members.Contains(user))
            {
                return ConversationOutcome.Done;
            }

            NexusDbContext database = scope.Database;
            await database.ConversationMembers.Where(row => row.ConversationId == id && row.UserId == user)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            if (!await database.ConversationMembers.AnyAsync(row => row.ConversationId == id && row.Role == MemberRole.Owner, CancellationToken.None)
                .ConfigureAwait(false))
            {
                ConversationMember? longest = await database.ConversationMembers.AsTracking().Where(row => row.ConversationId == id)
                    .OrderBy(row => row.JoinedAt).ThenBy(row => row.UserId).FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
                if (longest is null)
                {
                    // Nobody is left: the conversation goes with its messages, since nobody can read them any more.
                    await database.Conversations.Where(row => row.Id == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
                    scope.Change.TellAboutConversation(id, scope.Members);
                    return ConversationOutcome.Done;
                }

                longest.Role = MemberRole.Owner;
            }

            scope.Advance();
            return ConversationOutcome.Done;
        }, cancellationToken);

    /// <summary>Owners make members owners, or owners members. The last owner stays one.</summary>
    public Task<ConversationOutcome> SetRoleAsync(SignedInDevice device, Guid id, Guid user, MemberRole role, CancellationToken cancellationToken) =>
        access.AsMemberAsync(device, id, [], async scope =>
        {
            if (OwnerOfGroup(scope) is { } refused)
            {
                return refused;
            }

            // The memberships are tracked already: this finds the loaded row.
            ConversationMember? target = await scope.Database.ConversationMembers.AsTracking()
                .FirstOrDefaultAsync(row => row.ConversationId == id && row.UserId == user, CancellationToken.None).ConfigureAwait(false);
            if (target is null)
            {
                return ConversationOutcome.UserNotFound;
            }

            if (target.Role == role)
            {
                return ConversationOutcome.Done;
            }

            if (role == MemberRole.Member && !await scope.Database.ConversationMembers
                .AnyAsync(row => row.ConversationId == id && row.Role == MemberRole.Owner && row.UserId != user, CancellationToken.None).ConfigureAwait(false))
            {
                return ConversationOutcome.OwnersOnly; // Somebody has to stay owner.
            }

            target.Role = role;
            scope.Advance();
            return ConversationOutcome.Done;
        }, cancellationToken);

    /// <summary>Marks messages as read on all devices of the user. It only ever moves forward, and not past the newest
    /// message. Every write of a membership holds the lock of its user, so no conversation lock is needed.</summary>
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
                select new { Member = member, conversation.LastSequence })
                .FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (found is null)
            {
                return ConversationOutcome.NotFound;
            }

            long read = Math.Min(upTo, found.LastSequence);
            if (read > found.Member.ReadUpTo)
            {
                found.Member.ReadUpTo = read;
                change.TellAboutConversation(id, [me]); // The other devices of the same user.
            }

            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the conversation for everybody, with its messages, threads and reactions: owners of a group, either
    /// of the two in a direct conversation. The members are locked, since their memberships go. A direct conversation can be
    /// opened again afterwards, empty.</summary>
    public async Task<ConversationOutcome> DeleteAsync(SignedInDevice device, Guid id, CancellationToken cancellationToken)
    {
        ConversationKind? deleted = null;
        ConversationOutcome outcome = await access.AsMemberAsync(device, id, [], async scope =>
        {
            deleted = null; // The work may run more than once.
            if (scope.Conversation.Kind == ConversationKind.Group && scope.Me.Role != MemberRole.Owner)
            {
                return ConversationOutcome.OwnersOnly;
            }

            scope.Change.RequireLocked([.. scope.Members]);
            await scope.Database.Conversations.Where(row => row.Id == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            scope.Change.TellAboutConversation(id, scope.Members);
            deleted = scope.Conversation.Kind;
            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        if (deleted is { } kind)
        {
            Deleted(logger, kind);
        }

        return outcome;
    }

    /// <summary>Clears the history for the own user only: messages up to <paramref name="upTo"/>, and their threads, are no
    /// longer shown to them and count as read; the others keep theirs. It only moves forward, and not past the newest message,
    /// so a message that arrives meanwhile stays. Every write of a membership holds the lock of its user.</summary>
    public async Task<ConversationOutcome> ClearAsync(SignedInDevice device, Guid id, long upTo, CancellationToken cancellationToken)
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
                select new { Member = member, conversation.LastSequence })
                .FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (found is null)
            {
                return ConversationOutcome.NotFound;
            }

            long cleared = Math.Min(upTo, found.LastSequence);
            if (cleared > found.Member.VisibleAfter)
            {
                found.Member.VisibleAfter = cleared;
                found.Member.ReadUpTo = Math.Max(found.Member.ReadUpTo, cleared);
                change.TellAboutConversation(id, [me]); // The other devices of the same user.
            }

            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <returns>Why the own user cannot change the group, or <c>null</c> if they can.</returns>
    private static ConversationOutcome? OwnerOfGroup(MemberScope scope) =>
        scope.Conversation.Kind == ConversationKind.Direct ? ConversationOutcome.Direct
        : scope.Me.Role != MemberRole.Owner ? ConversationOutcome.OwnersOnly
        : null;

    private static Guid Create(
        Change change, ConversationKind kind, string? name, HistoryRule history, string? pair, IEnumerable<(Guid User, MemberRole Role)> members)
    {
        Guid id = Guid.CreateVersion7();
        change.Database.Conversations.Add(new Conversation
        {
            Id = id,
            Kind = kind,
            Name = name,
            PairKey = pair,
            History = history,
            CreatedAt = change.Now,
            ActiveAt = change.Now,
            Version = 1,
        });
        List<Guid> users = [];
        foreach ((Guid user, MemberRole role) in members)
        {
            change.Database.ConversationMembers.Add(Membership(id, user, role, change.Now, visibleAfter: 0));
            users.Add(user);
        }

        change.TellAboutConversation(id, users);
        return id;
    }

    private static ConversationMember Membership(Guid conversation, Guid user, MemberRole role, DateTimeOffset now, long visibleAfter) => new()
    {
        ConversationId = conversation,
        UserId = user,
        Role = role,
        JoinedAt = now,
        VisibleAfter = visibleAfter,
        ReadUpTo = visibleAfter,
    };

    /// <summary>Users who can be added: they exist and are not disabled.</summary>
    private static async Task<bool> FindableAsync(NexusDbContext database, Guid[] users) =>
        users.Length == 0 || await database.Users.CountAsync(user => users.Contains(user.Id) && !user.Disabled, CancellationToken.None)
            .ConfigureAwait(false) == users.Length;

    private static bool IsUnique(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    [LoggerMessage(EventId = 2022, Level = LogLevel.Information, Message = "A {Kind} conversation was deleted by a member")]
    private static partial void Deleted(ILogger logger, ConversationKind kind);
}
