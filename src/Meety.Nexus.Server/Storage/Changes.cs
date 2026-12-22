using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Meety.Nexus.Server.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Meety.Nexus.Server.Storage;

/// <summary>One running change: the database inside its transaction and the users whose rows are
/// locked.</summary>
public sealed class Change
{
    private readonly IReadOnlySet<Guid> _locked;
    private readonly Dictionary<Guid, long> _revisions = [];
    private readonly HashSet<Guid> _signedOut = [];
    private readonly List<AuditRecord> _records = [];
    private readonly Dictionary<Guid, HashSet<Guid>> _conversationNews = [];

    internal Change(NexusDbContext database, IReadOnlySet<Guid> locked, DateTimeOffset now)
    {
        Database = database;
        _locked = locked;
        Now = now;
    }

    public NexusDbContext Database { get; }

    /// <summary>The time of the change, taken after waiting for the locks. Somebody who waited past
    /// a deadline is therefore too late.</summary>
    public DateTimeOffset Now { get; }

    /// <summary>The new revisions so far. The notifiers get them after the commit.</summary>
    internal IReadOnlyDictionary<Guid, long> Revisions => _revisions;

    internal IReadOnlyCollection<Guid> SignedOut => _signedOut;

    internal IReadOnlyCollection<AuditRecord> Records => _records;

    /// <summary>For each user, the conversations that have changed.</summary>
    internal IReadOnlyDictionary<Guid, HashSet<Guid>> ConversationNews => _conversationNews;

    /// <summary>After the commit, these users' clients are told to look at this conversation again. Needs no lock: it
    /// says nothing that they could not read anyway.</summary>
    public void TellAboutConversation(Guid conversation, IEnumerable<Guid> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        foreach (Guid user in users)
        {
            if (!_conversationNews.TryGetValue(user, out HashSet<Guid>? conversations))
            {
                _conversationNews[user] = conversations = [];
            }

            conversations.Add(conversation);
        }
    }

    /// <summary>Saved together with the change, so there is no change without its record. After the commit
    /// it also goes to the log.</summary>
    public void Record(AuditRecord record)
    {
        Database.AuditRecords.Add(record);
        _records.Add(record);
    }

    /// <summary>Removes devices, and the unused codes of their user: otherwise a removed device could come
    /// back with a code that it created before. After the commit their streams are closed.</summary>
    /// <param name="user">Whose devices.</param>
    /// <param name="device">Only this one, or <c>null</c> for all.</param>
    /// <param name="keepCode">For a device that nobody has removed deliberately.</param>
    /// <returns>How many there were. The code is withdrawn in any case, except if one device is named and is not there.</returns>
    public async Task<int> SignOutAsync(Guid user, Guid? device, bool keepCode = false)
    {
        RequireLocked(user);
        List<Guid> found = await Database.Devices
            .Where(row => row.UserId == user && (device == null || row.Id == device))
            .Select(row => row.Id).ToListAsync(CancellationToken.None).ConfigureAwait(false);
        if (device is not null && found.Count == 0)
        {
            return 0;
        }

        if (!keepCode)
        {
            await Database.Codes.Where(code => code.UserId == user).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await Database.EmailCodes.Where(code => code.UserId == user && code.Purpose == EmailCodePurpose.SignIn)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await Database.Devices.Where(row => found.Contains(row.Id)).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        _signedOut.UnionWith(found);
        await RaiseRevisionsAsync(user).ConfigureAwait(false);
        return found.Count;
    }

    /// <summary>Call this with everybody for whom a call has changed. They get a new revision, and
    /// after the commit their clients are told to look again.</summary>
    public async Task RaiseRevisionsAsync(params Guid[] users)
    {
        RequireLocked(users);
        await Database.Users.Where(user => users.Contains(user.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.Revision, user => user.Revision + 1), CancellationToken.None).ConfigureAwait(false);
        foreach (var user in await Database.Users.Where(user => users.Contains(user.Id))
            .Select(user => new { user.Id, user.Revision }).ToListAsync(CancellationToken.None).ConfigureAwait(false))
        {
            _revisions[user.Id] = user.Revision;
        }
    }

    /// <summary>Call this as soon as another user turns out to be involved, before deciding
    /// anything. If that user is not locked yet, the change begins again with all of them.</summary>
    public void RequireLocked(params ReadOnlySpan<Guid> users)
    {
        foreach (Guid user in users)
        {
            if (!_locked.Contains(user))
            {
                throw new MoreUsersInvolvedException(users.ToArray());
            }
        }
    }
}

internal sealed class MoreUsersInvolvedException(Guid[] users) : Exception("More users are involved than were locked.")
{
    public Guid[] Users { get; } = users;
}

/// <summary>
/// The only way to change data. Each change is one short transaction that
/// <list type="number">
/// <item>proves that this server owns the database, and keeps another from taking over meanwhile;</item>
/// <item>locks the rows of the users involved, in the order of their IDs;</item>
/// <item>takes the time, does the work and commits;</item>
/// <item>tells the notifiers whose calls have changed.</item>
/// </list>
/// The work may run more than once. It must not have effects outside the database, must not wait
/// for anything else, and reads everything it decides on through <see cref="Change.Database"/>.
/// </summary>
public sealed partial class Changes(
    IDbContextFactory<NexusDbContext> contexts,
    NpgsqlDataSource connections,
    DatabaseOwner owner,
    DatabaseOwnerTimes times,
    TimeProvider time,
    IEnumerable<INotifier> notifiers,
    ILogger<Changes> logger)
{
    private const int MaxAttempts = 3;

    /// <summary>How long a change may begin again because more users turn out to be involved. Where many
    /// people call each other at once, this can happen several times in a row. It comes to an end, because
    /// the users from before stay locked.</summary>
    private static readonly TimeSpan Widening = TimeSpan.FromSeconds(3);

    /// <param name="users">The users involved as far as they are known; see <see cref="Change.RequireLocked"/>.</param>
    /// <param name="work">Decides and changes. Saving and committing happen afterwards.</param>
    /// <param name="cancellationToken">Counts only until the first transaction begins. After that the
    /// change is completed, even if the caller has gone and the change has to begin again.</param>
    /// <param name="during">For work that has begun under an ownership and may not be finished under
    /// another one, for example because the database was restored in between.</param>
    /// <exception cref="ChangeRefusedException">Nothing was changed.</exception>
    /// <exception cref="ChangeUncertainException">The result is unknown.</exception>
    public async Task<T> RunAsync<T>(IEnumerable<Guid> users, Func<Change, Task<T>> work, CancellationToken cancellationToken, Ownership? during = null)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(work);
        HashSet<Guid> involved = [.. users];
        int attempt = 1;
        long began = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return await RunOnceAsync(involved, work, during, cancellationToken).ConfigureAwait(false);
            }
            catch (MoreUsersInvolvedException more) when (Stopwatch.GetElapsedTime(began) < Widening)
            {
                involved.UnionWith(more.Users);
                cancellationToken = CancellationToken.None; // It has begun.
            }
            catch (MoreUsersInvolvedException more)
            {
                throw new ChangeRefusedException(ChangeRefusal.Busy, more);
            }
            catch (Exception exception) when (exception is not (ChangeRefusedException or ChangeUncertainException)
                && DatabaseFailures.Classify(exception) is not DatabaseFailure.None)
            {
                DatabaseFailure failure = DatabaseFailures.Classify(exception);
                bool repeat = failure is DatabaseFailure.Conflict or DatabaseFailure.ConnectionLost;
                if (!repeat || attempt == MaxAttempts)
                {
                    throw new ChangeRefusedException(
                        failure is DatabaseFailure.Conflict or DatabaseFailure.LockTimeout ? ChangeRefusal.Busy : ChangeRefusal.DatabaseUnavailable,
                        exception);
                }

                Repeating(logger, failure, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds((100 * attempt) + Random.Shared.Next(50)), CancellationToken.None).ConfigureAwait(false);
                attempt++;
                cancellationToken = CancellationToken.None;
            }
        }
    }

    private async Task<T> RunOnceAsync<T>(HashSet<Guid> involved, Func<Change, Task<T>> work, Ownership? during, CancellationToken cancellationToken)
    {
        if (owner.Current is not { } ownership || (during is not null && during != ownership))
        {
            throw new ChangeRefusedException(ChangeRefusal.NotOwner);
        }

        string transactionId;
        T result;
        Change change;
        Exception? broken = null;

        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            // Otherwise EF Core hides the loss of the connection after saving, and the next command fails for
            // a reason that looks like a mistake. A change is rolled back as a whole, so nobody needs them.
            database.Database.AutoSavepointsEnabled = false;
            await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            // From here on nothing can be cancelled by the caller.
            IDbContextTransaction transaction = await database.Database
                .BeginTransactionAsync(IsolationLevel.ReadCommitted, CancellationToken.None)
                .ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                transactionId = await ProveOwnershipAsync(database, transaction, ownership).ConfigureAwait(false);
                if (involved.Count > 0)
                {
                    Guid[] ids = [.. involved];
                    long waiting = Stopwatch.GetTimestamp();
                    await database.Database
                        .ExecuteSqlAsync($"SELECT 1 FROM users WHERE id = ANY ({ids}) ORDER BY id FOR NO KEY UPDATE", CancellationToken.None)
                        .ConfigureAwait(false);
                    Metrics.LockWaits.Record(Stopwatch.GetElapsedTime(waiting).TotalSeconds);
                }

                change = new Change(database, involved, time.GetUtcNow().ToStoredPrecision());
                result = await work(change).ConfigureAwait(false);
                await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (DatabaseFailures.LeavesCommitOpen(exception))
                {
                    broken = exception;
                }

                if (broken is null)
                {
                    Tell(change);
                    return result;
                }
            }
        }

        // Here the broken connection is closed, so PostgreSQL ends the transaction if it is still open.
        switch (await AskForResultAsync(transactionId, ownership).ConfigureAwait(false))
        {
            case true:
                CommitConfirmed(logger);
                Tell(change);
                return result;
            case false:
                throw broken; // Rolled back: the same as losing the connection before the commit.
            default:
                ResultUnknown(logger, broken);
                Tell(change, uncertain: true);
                throw new ChangeUncertainException(broken);
        }
    }

    /// <summary>Runs after the commit and whether or not the request still waits for its answer.</summary>
    private void Tell(Change change, bool uncertain = false)
    {
        foreach (AuditRecord record in change.Records)
        {
            Metrics.AdministrativeActions.Add(1, new KeyValuePair<string, object?>("action", record.Action.ToString()));
            Recorded(
                logger, record.Action, record.Succeeded ? uncertain ? "uncertain" : "done" : "refused",
                record.Local ? "the command line" : record.AdministratorId?.ToString() ?? "a stranger", record.UserId, record.SubjectId, record.Count);
        }

        if (change.ConversationNews.Count > 0)
        {
            foreach (INotifier notifier in notifiers)
            {
#pragma warning disable CA1031 // The change is saved. Nobody can undo it because telling has failed.
                try
                {
                    notifier.ConversationsChanged(change.ConversationNews); // Also when uncertain: it only says "look again".
                }
                catch (Exception exception)
                {
                    CannotTell(logger, exception);
                }
#pragma warning restore CA1031
            }
        }

        IReadOnlyDictionary<Guid, long> revisions = change.Revisions;
        if (revisions.Count == 0)
        {
            return;
        }

        Guid[] users = [.. revisions.Keys];
        foreach (INotifier notifier in notifiers)
        {
#pragma warning disable CA1031 // The change is saved. Nobody can undo it because telling has failed.
            try
            {
                if (!uncertain)
                {
                    if (change.SignedOut.Count > 0)
                    {
                        notifier.SignedOut(change.SignedOut);
                    }

                    notifier.Changed(revisions);
                    continue;
                }
            }
            catch (Exception exception)
            {
                CannotTell(logger, exception);
            }

            try
            {
                notifier.Uncertain(users);
            }
            catch (Exception exception)
            {
                CannotTell(logger, exception);
            }
#pragma warning restore CA1031
        }
    }

    /// <summary>Holds a shared lock on the owner's row until the end of the transaction. A new owner
    /// has to change that row, so it waits for this change; afterwards the check fails here.</summary>
    /// <returns>The ID under which PostgreSQL can tell the result later.</returns>
    private async Task<string> ProveOwnershipAsync(NexusDbContext database, IDbContextTransaction transaction, Ownership ownership)
    {
        DbCommand command = database.Database.GetDbConnection().CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = "SELECT owner, pg_current_xact_id()::text FROM instance WHERE id = 1 FOR SHARE";
            DbDataReader reader = await command.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false) && reader.GetGuid(0) == ownership.Id)
                {
                    return reader.GetString(1);
                }
            }
        }

        owner.Doubt(ownership);
        throw new ChangeRefusedException(ChangeRefusal.NotOwner);
    }

    /// <returns><c>true</c> committed, <c>false</c> rolled back, <c>null</c> unknown.</returns>
    /// <remarks>After a crash PostgreSQL gives the ID of a lost transaction to a new one, and "committed" can
    /// then mean that one. A crash ends every connection, so the answer counts only if the connection that
    /// proves the ownership is older than the change and still there.</remarks>
    private async Task<bool?> AskForResultAsync(string transactionId, Ownership ownership)
    {
        long started = Stopwatch.GetTimestamp();
        do
        {
            try
            {
                NpgsqlCommand command = connections.CreateCommand("SELECT pg_xact_status($1::xid8)");
                await using (command.ConfigureAwait(false))
                {
                    command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = transactionId });
                    switch (await command.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false) as string)
                    {
                        case "committed":
                            return await owner.IsStillConnectedAsync(ownership).ConfigureAwait(false) ? true : null;
                        case "aborted":
                            return false;
                        case "in progress":
                            break;
                        default:
                            return null;
                    }
                }
            }
            catch (NpgsqlException exception) when (DatabaseFailures.Classify(exception) is not DatabaseFailure.None)
            {
                // Not reachable yet.
            }
            catch (PostgresException)
            {
                return null; // For example an ID from the future: a different database answers.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), CancellationToken.None).ConfigureAwait(false);
        }
        while (Stopwatch.GetElapsedTime(started) < times.AskForResult);

        return null;
    }

    [LoggerMessage(EventId = 1100, Level = LogLevel.Information, Message = "Repeating a change after {Failure} (attempt {Attempt})")]
    private static partial void Repeating(ILogger logger, DatabaseFailure failure, int attempt);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Information, Message = "The connection was lost during a commit; the database confirms that the change was saved")]
    private static partial void CommitConfirmed(ILogger logger);

    [LoggerMessage(EventId = 1102, Level = LogLevel.Error, Message = "The connection was lost during a commit, and the result is unknown")]
    private static partial void ResultUnknown(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1104, Level = LogLevel.Information, Message = "Audit: {Action} {Result} by {Who} (user {UserId}, subject {SubjectId}, count {Count})")]
    private static partial void Recorded(ILogger logger, AuditAction action, string result, string who, Guid? userId, Guid? subjectId, int? count);

    [LoggerMessage(EventId = 1103, Level = LogLevel.Error, Message = "A change was saved, but telling the clients has failed")]
    private static partial void CannotTell(ILogger logger, Exception exception);
}

internal static class StoredTime
{
    /// <summary>Milliseconds, so that a saved and a calculated time are equal.</summary>
    public static DateTimeOffset ToStoredPrecision(this DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);
}
