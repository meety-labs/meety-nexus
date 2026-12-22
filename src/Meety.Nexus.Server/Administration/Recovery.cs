using System.Linq.Expressions;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Administration;

/// <param name="Users">How many had something to lose.</param>
/// <param name="Devices">How many were signed out.</param>
/// <param name="Invitations">How many open invitations were withdrawn.</param>
public sealed record RevokedSignIns(int Users, int Devices, int Invitations);

/// <summary>Temporary data from before the last start, for example from a backup.</summary>
/// <param name="Before">The last start of the server. Only what nobody has used since counts.</param>
/// <param name="Calls">That are not over.</param>
/// <param name="MeetingsReady">Those among them with a meeting. People may still be talking there.</param>
/// <param name="Codes">Unused one-time codes, also those sent by e-mail, and open invitations.</param>
/// <param name="Sessions">Of other administrators, or other sign-ins of the same one.</param>
/// <param name="Requests">Remembered starts of calls.</param>
public sealed record Leftovers(DateTimeOffset Before, int Calls, int MeetingsReady, int Codes, int Sessions, int Requests);

/// <summary>For the day after an incident or a restore. Each is many small changes, so it does not hold up
/// calls, and can be started again if it was interrupted. Every change leaves its own audit record.</summary>
public sealed class Recovery(
    Changes changes, CallService calls, ProtectionKeys keys, DatabaseOwner owner, IDbContextFactory<NexusDbContext> contexts, TimeProvider time)
{
    /// <summary>Signs out all devices of all users, withdraws all codes and invitations, and ends all calls.</summary>
    /// <param name="actor">Who does it.</param>
    /// <param name="cancellationToken">Counts until the first change.</param>
    public async Task<RevokedSignIns> RevokeAllAsync(Actor actor, CancellationToken cancellationToken)
    {
        await RecordBeginningAsync(actor, AuditAction.RevokeAll, cancellationToken).ConfigureAwait(false);
        Guid[] users = await ReadAsync(database => database.Users
            .Where(user => database.Devices.Any(device => device.UserId == user.Id) || database.Codes.Any(code => code.UserId == user.Id)
                || database.EmailCodes.Any(code => code.UserId == user.Id)
                || database.ActiveCalls.Any(active => active.UserId == user.Id))
            .Select(user => user.Id).ToArrayAsync(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        int devices = 0;
        foreach (Guid user in users)
        {
            devices += await calls.EndingCallOfAsync(user, async change =>
            {
                int removed = await change.SignOutAsync(user, null).ConfigureAwait(false);
                // Signing out leaves them, for a device that only signs itself out. Here all codes go.
                await change.Database.EmailCodes.Where(code => code.UserId == user).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
                await change.RecordAsync(actor, AuditAction.RevokeAll, user, count: removed).ConfigureAwait(false);
                return removed;
            }, CancellationToken.None).ConfigureAwait(false);
        }

        int invitations = await changes.RunAsync([], change => WithdrawInvitationsAsync(change, actor, null), CancellationToken.None).ConfigureAwait(false);
        return new RevokedSignIns(users.Length, devices, invitations);
    }

    /// <summary>Only for information: until the cleanup begins, some of it may be used or over.</summary>
    public async Task<Leftovers> FindLeftoversAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        DateTimeOffset before = Owned().Since;
        DateTimeOffset now = time.GetUtcNow();
        return await ReadAsync(async database => new Leftovers(
            before,
            await database.Calls.CountAsync(LeftCalls(before), cancellationToken).ConfigureAwait(false),
            await database.Calls.Where(LeftCalls(before)).CountAsync(call => call.State == CallState.Ready, cancellationToken).ConfigureAwait(false),
            await database.Codes.CountAsync(code => code.CreatedAt < before, cancellationToken).ConfigureAwait(false)
                + await database.EmailCodes.CountAsync(code => code.CreatedAt < before, cancellationToken).ConfigureAwait(false)
                + await database.Invitations.CountAsync(row => row.CreatedAt < before && row.UsedAt == null && row.WithdrawnAt == null && row.ExpiresAt > now, cancellationToken).ConfigureAwait(false),
            await database.AdminSessions.CountAsync(LeftSessions(before, actor), cancellationToken).ConfigureAwait(false),
            await LeftRequests(database, before).CountAsync(cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks everything again while it is locked, and leaves alone what somebody has used since the start. The sweep of
    /// the file store waits for an administrator afterwards.</summary>
    /// <param name="actor">Who does it. This session stays.</param>
    /// <param name="cancellationToken">Counts until the first change.</param>
    /// <returns>What was really removed.</returns>
    public async Task<Leftovers> CleanUpAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        Ownership ownership = Owned();
        DateTimeOffset before = ownership.Since;
        await RecordBeginningAsync(actor, AuditAction.Cleanup, cancellationToken).ConfigureAwait(false);

        (Guid Id, bool Ready)[] left = await ReadAsync(async database => (await database.Calls.Where(LeftCalls(before))
            .Select(call => new { call.Id, Ready = call.State == CallState.Ready }).ToArrayAsync(CancellationToken.None).ConfigureAwait(false))
            .Select(call => (call.Id, call.Ready)).ToArray(), CancellationToken.None).ConfigureAwait(false);
        (int ended, int ready) = (0, 0);
        foreach ((Guid call, bool hasMeeting) in left)
        {
            if (await calls.EndRestoredAsync(ownership, call, change => change.RecordAsync(actor, AuditAction.Cleanup, subject: call)).ConfigureAwait(false))
            {
                ended++;
                ready += hasMeeting ? 1 : 0;
            }
        }

        int codes = 0;
        foreach (Guid user in await ReadAsync(database => database.Codes.Where(code => code.CreatedAt < before).Select(code => code.UserId)
            .Union(database.EmailCodes.Where(code => code.CreatedAt < before).Select(code => code.UserId))
            .ToArrayAsync(CancellationToken.None), CancellationToken.None).ConfigureAwait(false))
        {
            codes += await changes.RunAsync([user], async change =>
            {
                int withdrawn = await change.Database.Codes.Where(code => code.UserId == user && code.CreatedAt < before)
                    .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false)
                    + await change.Database.EmailCodes.Where(code => code.UserId == user && code.CreatedAt < before)
                    .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
                if (withdrawn > 0)
                {
                    await change.RecordAsync(actor, AuditAction.WithdrawCode, user).ConfigureAwait(false);
                }

                return withdrawn;
            }, CancellationToken.None, ownership).ConfigureAwait(false);
        }

        codes += await changes.RunAsync([], change => WithdrawInvitationsAsync(change, actor, before), CancellationToken.None, ownership).ConfigureAwait(false);
        (int sessions, int requests) = await changes.RunAsync([], async change =>
        {
            int endedSessions = await change.Database.AdminSessions.Where(LeftSessions(before, actor)).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            int forgotten = await LeftRequests(change.Database, before).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await change.RecordAsync(actor, AuditAction.Cleanup, count: endedSessions).ConfigureAwait(false);

            // After a restore the store may hold files that the database does not know yet: an administrator decides.
            await FileChecks.PauseSweepAsync(change).ConfigureAwait(false);
            return (endedSessions, forgotten);
        }, CancellationToken.None, ownership).ConfigureAwait(false);
        return new Leftovers(before, ended, ready, codes, sessions, requests);
    }

    /// <summary>The links of present calls are encrypted with the keys, so these calls end. The meetings go on,
    /// and everybody stays signed in.</summary>
    /// <returns>How many calls were ended.</returns>
    public async Task<int> RenewKeysAsync(Actor actor)
    {
        await keys.RenewAsync(change => change.RecordAsync(actor, AuditAction.RenewKeys, dangerous: true)).ConfigureAwait(false);
        Guid[] ready = await ReadAsync(
            database => database.Calls.Where(call => call.State == CallState.Ready).Select(call => call.Id).ToArrayAsync(CancellationToken.None),
            CancellationToken.None).ConfigureAwait(false);
        foreach (Guid call in ready)
        {
            await calls.EndUnreadableAsync(call, CancellationToken.None).ConfigureAwait(false);
        }

        return ready.Length;
    }

    private static async Task<int> WithdrawInvitationsAsync(Change change, Actor actor, DateTimeOffset? createdBefore)
    {
        int withdrawn = await Invitations.WithdrawOpenAsync(change, createdBefore).ConfigureAwait(false);
        if (withdrawn > 0)
        {
            await change.RecordAsync(actor, AuditAction.WithdrawInvitation, count: withdrawn).ConfigureAwait(false);
        }

        return withdrawn;
    }

    private static Expression<Func<Call, bool>> LeftCalls(DateTimeOffset before) => call => call.Deadline != null && call.ChangedAt < before;

    private static Expression<Func<AdminSession, bool>> LeftSessions(DateTimeOffset before, Actor actor) =>
        session => session.LastUsedAt < before && session.Id != actor.SessionId;

    private static IQueryable<StartRequest> LeftRequests(NexusDbContext database, DateTimeOffset before) =>
        database.StartRequests.Where(request => database.Calls.Any(call => call.Id == request.CallId && call.CreatedAt < before));

    private Ownership Owned() => owner.Current ?? throw new ChangeRefusedException(ChangeRefusal.NotOwner);

    private Task<bool> RecordBeginningAsync(Actor actor, AuditAction action, CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        await change.RecordAsync(actor, action, dangerous: true).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    private async Task<T> ReadAsync<T>(Func<NexusDbContext, Task<T>> read, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await read(database).ConfigureAwait(false);
        }
    }
}
