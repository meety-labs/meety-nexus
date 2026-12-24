using System.Diagnostics;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Calls;

/// <param name="RequestId">The same for every repetition of one attempt.</param>
/// <param name="Recipient">Who is called.</param>
/// <param name="Type">What the caller has in mind. It switches nothing on.</param>
/// <param name="EndCall">A call of the own user that was forgotten and shall end first.</param>
public sealed record StartOrder(Guid RequestId, Guid Recipient, CallType Type, Guid? EndCall);

public enum CallOutcome
{
    Done,

    /// <summary>There is no such call for this user.</summary>
    UnknownCall,

    /// <summary>Something else was first.</summary>
    Refused,

    UnknownUser,

    /// <summary>The own user is in a call.</summary>
    InACall,

    /// <summary>The request ID was used for something else.</summary>
    RequestIdReused,

    /// <summary>The history is not the one that the user has seen.</summary>
    HistoryChanged,
}

/// <summary>A ready call as the meeting watcher sees it.</summary>
/// <param name="Id">The call.</param>
/// <param name="Occurrence">Its meeting's, once known.</param>
/// <param name="ReadyAt">The allowance counts from then.</param>
/// <param name="Caller">As far as the last reading says.</param>
/// <param name="Recipient">As far as the last reading says.</param>
/// <param name="CallerParticipant">Meety's id of the caller, once admitted.</param>
/// <param name="RecipientParticipant">Meety's id of the recipient, once admitted.</param>
public sealed record ReadyCall(
    Guid Id, string? Occurrence, DateTimeOffset ReadyAt, PartyPresence Caller, PartyPresence Recipient, string? CallerParticipant, string? RecipientParticipant);

/// <param name="Outcome">What became of the action.</param>
/// <param name="Situation">The own user afterwards.</param>
/// <param name="Call">The call the action was about, also if it has ended.</param>
public sealed record CallResult(CallOutcome Outcome, Situation? Situation = null, CallView? Call = null);

/// <summary>The only place that writes calls. Every change locks both people, applies a passed
/// deadline, asks <see cref="CallRules"/> and saves.</summary>
public sealed partial class CallService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, IOptions<CallOptions> options, TimeProvider time, ILogger<CallService> logger)
{
    /// <summary>A start that is repeated later than this after the end of its call is a new one.</summary>
    private static readonly TimeSpan RequestIdLifetime = TimeSpan.FromMinutes(10);

    /// <summary>So long a call that is over counts in the sums for the operator, also if nobody sees it any more.</summary>
    private static readonly TimeSpan Counted = TimeSpan.FromDays(7);

    /// <summary>Calls whose people are forgotten in one change, and so at most twice as many users locked.</summary>
    internal const int OldPerBatch = 200;

    public Task<CallResult> StartAsync(SignedInDevice device, StartOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(order);
        Guid id = Guid.NewGuid();
        return RunAsync([device.User.Id, order.Recipient], async work =>
        {
            await work.Change.RequireSignedInAsync(device).ConfigureAwait(false);
            (CallOutcome outcome, Guid? call) = await StartAsync(work, device, order, id).ConfigureAwait(false);
            return await ResultAsync(work, device, outcome, call).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task<CallResult> ActAsync(SignedInDevice device, Guid callId, CallAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return RunAsync([me], async work =>
        {
            await work.Change.RequireSignedInAsync(device).ConfigureAwait(false);
            await CurrentAsync(work, me).ConfigureAwait(false); // The answer also contains the present call, which can be another one.
            if (await LoadAsync(work, callId, me).ConfigureAwait(false) is not { } call)
            {
                return new CallResult(CallOutcome.UnknownCall);
            }

            (CallProgress next, Verdict verdict) = CallRules.Apply(
                Progress(call), action, call.CallerId == me ? CallRole.Caller : CallRole.Recipient, device.DeviceId, work.Change.Now, options.Value);
            if (verdict is Verdict.Done)
            {
                await SaveAsync(work, call, next).ConfigureAwait(false);
            }

            if (action is CallAction.ReportRinging or CallAction.ReportNotified && verdict is not Verdict.Refused)
            {
                await SaveReportAsync(work, call.Id, device.DeviceId).ConfigureAwait(false);
            }

            return await ResultAsync(work, device, verdict is Verdict.Refused ? CallOutcome.Refused : CallOutcome.Done, call.Id).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>What a device shows. A passed deadline is applied first, so nobody reads a state that
    /// is over.</summary>
    public async Task<Situation> SituationAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        while (true)
        {
            Situation situation = await ReadAsync(
                database => database.SituationAsync(device.User.Id, device.DeviceId, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (situation.Current is not { } call || !IsOver(call))
            {
                return situation;
            }

            await ApplyDeadlineAsync(call.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns><c>null</c> if the user does not take part in such a call.</returns>
    public async Task<CallView?> FindAsync(SignedInDevice device, Guid callId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        while (true)
        {
            CallView? call = await ReadAsync(
                database => database.CallAsync(callId, device.User.Id, device.DeviceId, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (call is null || !IsOver(call))
            {
                return call;
            }

            await ApplyDeadlineAsync(callId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc cref="CallHistory.HistoryAsync"/>
    public Task<PastCalls> HistoryAsync(SignedInDevice device, bool missed, Guid? before, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return ReadAsync(database => database.HistoryAsync(device.User.Id, missed, before, cancellationToken), cancellationToken);
    }

    /// <summary>Removes the calls that are over from the history of this user only.</summary>
    /// <param name="device">Whose history.</param>
    /// <param name="seen">The revision of the history the user has before their eyes. If something has
    /// changed since, nothing is cleared, so that no missed call disappears unseen.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    public Task<CallResult> ClearHistoryAsync(SignedInDevice device, long? seen, CancellationToken cancellationToken) =>
        ChangeHistoryAsync(device, seen, async (calls, me) =>
            await calls.Where(call => call.EndedAt != null && call.CallerId == me && !call.ClearedByCaller)
                .ExecuteUpdateAsync(set => set.SetProperty(call => call.ClearedByCaller, true), CancellationToken.None).ConfigureAwait(false)
            + await calls.Where(call => call.EndedAt != null && call.RecipientId == me && !call.ClearedByRecipient)
                .ExecuteUpdateAsync(set => set.SetProperty(call => call.ClearedByRecipient, true), CancellationToken.None).ConfigureAwait(false), cancellationToken);

    /// <summary>The user has seen the missed calls, so they are not new any more.</summary>
    /// <param name="device">Whose history.</param>
    /// <param name="seen">As for <see cref="ClearHistoryAsync"/>.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    public Task<CallResult> HistorySeenAsync(SignedInDevice device, long seen, CancellationToken cancellationToken) =>
        ChangeHistoryAsync(device, seen, (calls, me) => calls.MissedBy(me).Where(call => !call.SeenByRecipient)
            .ExecuteUpdateAsync(set => set.SetProperty(call => call.SeenByRecipient, true), CancellationToken.None), cancellationToken);

    /// <summary>Forgets whose calls those were that are too old, or that nobody sees any more because both people
    /// have cleared them or were removed. The latter stay as long as a repeated start still has to find them.
    /// Without people a call only counts in the sums for the operator, and is deleted when it is too old for them.
    /// The people get a new revision, so that their clients show it. In batches, so that few are locked at a time.</summary>
    internal async Task<int> DeleteOldAsync(CancellationToken cancellationToken)
    {
        int forgotten = 0;
        while (true)
        {
            int batch = await DeleteOldBatchAsync(cancellationToken).ConfigureAwait(false);
            forgotten += batch;
            if (batch < OldPerBatch)
            {
                return forgotten;
            }
        }
    }

    private Task<int> DeleteOldBatchAsync(CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            DateTimeOffset old = work.Change.Now.AddDays(-options.Value.HistoryDays);
            DateTimeOffset settled = work.Change.Now - RequestIdLifetime;
            DateTimeOffset uncounted = work.Change.Now - Counted;
            NexusDbContext database = work.Change.Database;
            var found = await database.Calls
                .Where(call => (call.CallerId != null || call.RecipientId != null) && (call.EndedAt < old || (call.EndedAt < settled
                    && (call.ClearedByCaller || call.CallerId == null) && (call.ClearedByRecipient || call.RecipientId == null))))
                .OrderBy(call => call.Id).Take(OldPerBatch).Select(call => new { call.Id, call.CallerId, call.RecipientId })
                .ToListAsync(CancellationToken.None).ConfigureAwait(false);
            Guid[] ids = [.. found.Select(call => call.Id)];
            Guid[] people = [.. found.SelectMany(call => new[] { call.CallerId, call.RecipientId }).OfType<Guid>().Distinct()];
            work.Change.RequireLocked(people);
            int forgotten = await database.Calls.Where(call => ids.Contains(call.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(call => call.CallerId, (Guid?)null).SetProperty(call => call.RecipientId, (Guid?)null), CancellationToken.None)
                .ConfigureAwait(false);
            if (people.Length > 0)
            {
                await work.Change.RaiseRevisionsAsync(people).ConfigureAwait(false);
            }

            IQueryable<Call> nobodys = database.Calls.Where(call => call.CallerId == null && call.RecipientId == null);
            await database.StartRequests.Where(request => nobodys.Any(call => call.Id == request.CallId))
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await nobodys.Where(call => call.EndedAt < uncounted).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            return forgotten;
        }, cancellationToken);

    /// <summary>Calls whose time is over, oldest first.</summary>
    internal Task<List<Guid>> OverdueAsync(int limit, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        return ReadAsync(
            database => database.Calls.Where(call => call.Deadline <= now).OrderBy(call => call.Deadline).Select(call => call.Id).Take(limit).ToListAsync(cancellationToken),
            cancellationToken);
    }

    internal Task ApplyDeadlineAsync(Guid callId, CancellationToken cancellationToken) =>
        RunAsync([], async work => await LoadAsync(work, callId).ConfigureAwait(false) is not null, cancellationToken);

    /// <summary>Whether this device may enter the call's meeting now: only the two devices that have the call, and only while
    /// it is ready. The device is checked under the lock, although nothing changes: once its removal is confirmed, it gets
    /// no admission any more.</summary>
    /// <param name="device">Who asks.</param>
    /// <param name="callId">The call.</param>
    /// <param name="admitted">Meety's id of this party after an admission: the meeting's status lists its connections under it.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    /// <returns>With the call's type and the device user's role when it may, and whether the party is in the meeting from
    /// another of its devices already.</returns>
    internal Task<(CallResult Result, MeetingEntry? Entry)> MeetingEntryAsync(
        SignedInDevice device, Guid callId, CancellationToken cancellationToken, string? admitted = null)
    {
        Guid me = device.User.Id;
        return RunAsync<(CallResult, MeetingEntry?)>([me], async work =>
        {
            await work.Change.RequireSignedInAsync(device).ConfigureAwait(false);
            await CurrentAsync(work, me).ConfigureAwait(false);
            if (await LoadAsync(work, callId, me).ConfigureAwait(false) is not { } call)
            {
                return (new CallResult(CallOutcome.UnknownCall), null);
            }

            // Every device of a party may enter: the one of the call, and others of the same user. While the party is in the
            // meeting, any further connection is additional, also from the device of the call: the user may still be in it
            // on the phone, and two open microphones feed back. A reload while Nexus still sees the party enters muted too.
            CallOutcome outcome = call.State is not CallState.Ready ? CallOutcome.Refused : CallOutcome.Done;
            bool caller = call.CallerId == me;
            MeetingEntry? entry = outcome is CallOutcome.Done
                ? new MeetingEntry(
                    call.Type, caller ? CallRole.Caller : CallRole.Recipient,
                    new PartyPresence(caller ? call.CallerJoined : call.RecipientJoined, caller ? call.CallerAbsentSince : call.RecipientAbsentSince).IsHere)
                : null;
            if (entry is { Role: CallRole.Caller } && admitted is not null)
            {
                call.CallerParticipant ??= admitted;
            }
            else if (entry is { Role: CallRole.Recipient } && admitted is not null)
            {
                call.RecipientParticipant ??= admitted;
            }

            return (await ResultAsync(work, device, outcome, callId).ConfigureAwait(false), entry);
        }, cancellationToken);
    }

    /// <summary>The calls that are ready, oldest first, with what Nexus knows of their meetings.</summary>
    internal Task<List<ReadyCall>> ReadyAsync(CancellationToken cancellationToken) =>
        ReadAsync(
            async database => (await database.Calls.Where(call => call.State == CallState.Ready).OrderBy(call => call.ChangedAt)
                .Select(call => new
                {
                    call.Id,
                    call.MeetingOccurrence,
                    call.ChangedAt,
                    call.CallerJoined,
                    call.CallerAbsentSince,
                    call.RecipientJoined,
                    call.RecipientAbsentSince,
                    call.CallerParticipant,
                    call.RecipientParticipant,
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ConvertAll(call => new ReadyCall(
                    call.Id, call.MeetingOccurrence, call.ChangedAt,
                    new PartyPresence(call.CallerJoined, call.CallerAbsentSince), new PartyPresence(call.RecipientJoined, call.RecipientAbsentSince),
                    call.CallerParticipant, call.RecipientParticipant)),
            cancellationToken);

    /// <summary>A reading of a ready call's running meeting: notes its occurrence if none is known yet, and who is there. Ends
    /// the call if one of the two is absent; its meeting is ended in the same change.</summary>
    /// <param name="ownership">The one under which Meety was asked.</param>
    /// <param name="callId">The call.</param>
    /// <param name="occurrence">The one that runs. A call with another one is not changed.</param>
    /// <param name="callerHere">The reading lists a connection of the caller.</param>
    /// <param name="recipientHere">The reading lists a connection of the recipient.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    internal Task PresenceSeenAsync(
        Ownership ownership, Guid callId, string occurrence, bool callerHere, bool recipientHere, CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { State: CallState.Ready } call || (call.MeetingOccurrence ?? occurrence) != occurrence)
            {
                return false;
            }

            call.MeetingOccurrence = occurrence;
            (PartyPresence caller, PartyPresence recipient, bool absent) = CallPresence.Observe(
                new PartyPresence(call.CallerJoined, call.CallerAbsentSince), new PartyPresence(call.RecipientJoined, call.RecipientAbsentSince),
                callerHere, recipientHere, call.ChangedAt, work.Change.Now, options.Value);
            (call.CallerJoined, call.CallerAbsentSince, call.RecipientJoined, call.RecipientAbsentSince) =
                (caller.Joined, caller.AbsentSince, recipient.Joined, recipient.AbsentSince);
            if (absent)
            {
                await SaveAsync(work, call, CallRules.EndReady(Progress(call), CallEndReason.Absent, work.Change.Now).Call).ConfigureAwait(false);
            }
            else
            {
                await work.Change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken, ownership);

    /// <summary>Meety has said that this occurrence of the call's meeting has ended. Of another occurrence, it changes nothing.</summary>
    internal Task MeetingEndedAsync(Ownership ownership, Guid callId, string occurrence, CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { State: CallState.Ready } call || call.MeetingOccurrence != occurrence)
            {
                return false;
            }

            await SaveAsync(work, call, CallRules.EndReady(Progress(call), CallEndReason.MeetingOver, work.Change.Now).Call).ConfigureAwait(false);
            return true;
        }, cancellationToken, ownership);

    /// <summary>Another occurrence runs under the call's name, so the call's own is gone: one name, one meeting. The call
    /// ends, and so does the meeting that runs, which no call has.</summary>
    /// <param name="ownership">The one under which Meety was asked.</param>
    /// <param name="callId">The call.</param>
    /// <param name="recorded">The occurrence the call had when Meety was asked; if it has another one now, nothing happens.</param>
    /// <param name="running">The occurrence Meety has reported.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    internal Task ReplacedMeetingAsync(Ownership ownership, Guid callId, string recorded, string running, CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { State: CallState.Ready } call || call.MeetingOccurrence != recorded)
            {
                return false;
            }

            EndMeeting(work, callId, running);
            await SaveAsync(work, call, CallRules.EndReady(Progress(call), CallEndReason.MeetingOver, work.Change.Now).Call).ConfigureAwait(false);
            return true;
        }, cancellationToken, ownership);

    /// <summary>What the cleanup needs to know of the calls of listed meetings, read without a lock.</summary>
    internal Task<Dictionary<Guid, (CallState State, string? Occurrence)>> CallsOfMeetingsAsync(Guid[] calls, CancellationToken cancellationToken) =>
        ReadAsync(
            async database => await database.Calls.Where(call => calls.Contains(call.Id))
                .ToDictionaryAsync(call => call.Id, call => (call.State, call.MeetingOccurrence), cancellationToken).ConfigureAwait(false),
            cancellationToken);

    /// <summary>Ends a listed meeting that no call needs any more: its call is over, or there is none. Decided under the call's
    /// lock, from the call as it is then; nothing happens if it is not over after all, or its end is written already.</summary>
    /// <param name="ownership">Nothing happens under another one.</param>
    /// <param name="callId">From the meeting's name.</param>
    /// <param name="occurrence">The listed one: only it is ended.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    internal Task<bool> EndUnneededMeetingAsync(Ownership ownership, Guid callId, string occurrence, CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            NexusDbContext database = work.Change.Database;
            string reference = MeetingEnd.ReferenceOf(callId);
            if ((await LoadAsync(work, callId).ConfigureAwait(false) is { } call && !CallRules.IsFinal(call.State))
                || await database.MeetingEnds.AnyAsync(end => end.Reference == reference && (end.Occurrence == occurrence || end.Occurrence == null), CancellationToken.None)
                    .ConfigureAwait(false))
            {
                return false;
            }

            EndMeeting(work, callId, occurrence);
            await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return true;
        }, cancellationToken, ownership);

    /// <summary>The meeting is over, so the call is too.</summary>
    /// <param name="ownership">The one under which Meety was asked.</param>
    /// <param name="callId">The call. Each has one meeting only.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    internal Task MeetingOverAsync(Ownership ownership, Guid callId, CancellationToken cancellationToken) =>
        ChangeAsync(callId, (_, progress, now) => CallRules.EndReady(progress, CallEndReason.MeetingOver, now), cancellationToken, ownership);

    /// <summary>For somebody who may not call any more: ends their call, before there is a meeting as if they had
    /// cancelled, declined or hung up, and does the rest in the same change.</summary>
    /// <param name="user">Is locked, and so is the other person.</param>
    /// <param name="rest">Runs after the end of the call.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    internal Task<T> EndingCallOfAsync<T>(Guid user, Func<Change, Task<T>> rest, CancellationToken cancellationToken) =>
        RunAsync([user], async work =>
        {
            if (await CurrentAsync(work, user).ConfigureAwait(false) is { } call)
            {
                await EndAsync(work, call, call.CallerId == user ? CallRole.Caller : CallRole.Recipient).ConfigureAwait(false);
            }

            await work.Change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return await rest(work.Change).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Ends a call that a backup has brought back, as if the caller had done it.</summary>
    /// <param name="ownership">Nothing happens under another one.</param>
    /// <param name="callId">The call.</param>
    /// <param name="record">Runs in the same change, if the call is ended.</param>
    /// <returns><c>false</c> if it is over already, or somebody has used it since the start of the ownership.</returns>
    internal Task<bool> EndRestoredAsync(Ownership ownership, Guid callId, Func<Change, Task> record) =>
        RunAsync([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { } call || CallRules.IsFinal(call.State) || call.ChangedAt >= ownership.Since)
            {
                return false;
            }

            await EndAsync(work, call, CallRole.Caller).ConfigureAwait(false);
            await record(work.Change).ConfigureAwait(false);
            return true;
        }, CancellationToken.None, ownership);

    /// <summary>Accepted calls for which nobody has asked Meety yet, oldest first.</summary>
    internal Task<List<Guid>> WithoutMeetingAsync(Guid[] except, int limit, CancellationToken cancellationToken) =>
        ReadAsync(
            database => database.Calls
                .Where(call => call.State == CallState.Provisioning && call.Deadline != null && call.MeetingRequestedAt == null && !except.Contains(call.Id))
                .OrderBy(call => call.AcceptedAt).Select(call => call.Id).Take(limit).ToListAsync(cancellationToken),
            cancellationToken);

    /// <summary>Notes that Meety is about to be asked.</summary>
    /// <param name="ownership">Until it ends, nobody else asks for a meeting for this call.</param>
    /// <param name="callId">The call.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    /// <returns>What to ask for and until when an answer is of use, or <c>null</c> if no meeting is wanted any more.</returns>
    internal Task<(CallType Type, DateTimeOffset Deadline)?> BeginMeetingAsync(Ownership ownership, Guid callId, CancellationToken cancellationToken) =>
        RunAsync<(CallType, DateTimeOffset)?>([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { State: CallState.Provisioning, MeetingRequestedAt: null, Deadline: { } deadline } call)
            {
                return null;
            }

            call.MeetingRequestedAt = work.Change.Now;
            return (call.Type, deadline);
        }, cancellationToken, ownership);

    /// <param name="ownership">The one under which Meety was asked. Under another one the answer does not count.</param>
    /// <param name="callId">The call.</param>
    /// <param name="occurrence">The life of the meeting Meety has created or found.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    /// <remarks>A meeting that comes too late, for a call that is over, is ended.</remarks>
    internal Task MeetingCreatedAsync(Ownership ownership, Guid callId, string occurrence, CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { } call)
            {
                EndMeeting(work, callId, occurrence);
                await work.Change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            (CallProgress next, Verdict verdict) = CallRules.MeetingAnswered(Progress(call), null, work.Change.Now, options.Value);
            if (verdict is Verdict.Done)
            {
                call.MeetingOccurrence = occurrence;
                await SaveAsync(work, call, next).ConfigureAwait(false);
                return true;
            }

            EndMeeting(work, callId, occurrence);
            await work.Change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return false;
        }, cancellationToken, ownership);

    internal Task MeetingFailedAsync(Ownership ownership, Guid callId, CallFailure failure, CancellationToken cancellationToken) =>
        ChangeAsync(callId, (_, progress, now) => CallRules.MeetingAnswered(progress, failure, now, options.Value), cancellationToken, ownership);

    /// <summary>Asks again for the meetings of accepted calls from before this server took over: Meety finds a meeting it has
    /// created already, and creates nothing after the call's deadline, which ends the call by itself. Call it before anything
    /// else asks for meetings under this ownership.</summary>
    internal Task RetryInterruptedAsync(Ownership ownership, CancellationToken cancellationToken) =>
        RunAsync([], async work =>
        {
            await work.Change.Database.Calls
                .Where(call => call.State == CallState.Provisioning && call.MeetingRequestedAt != null)
                .ExecuteUpdateAsync(set => set.SetProperty(call => call.MeetingRequestedAt, (DateTimeOffset?)null), CancellationToken.None).ConfigureAwait(false);
            return true;
        }, cancellationToken, ownership);

    /// <summary>A change that comes from the server itself and not from a device.</summary>
    private Task<bool> ChangeAsync(
        Guid callId, Func<Call, CallProgress, DateTimeOffset, (CallProgress Call, Verdict Verdict)> decide, CancellationToken cancellationToken, Ownership? during = null) =>
        RunAsync([], async work =>
        {
            if (await LoadAsync(work, callId).ConfigureAwait(false) is not { } call)
            {
                return false;
            }

            (CallProgress next, Verdict verdict) = decide(call, Progress(call), work.Change.Now);
            if (verdict is Verdict.Done)
            {
                await SaveAsync(work, call, next).ConfigureAwait(false);
            }

            return verdict is Verdict.Done;
        }, cancellationToken, during);

    /// <summary>Changes only what this user sees of calls that are over. The user's other devices learn
    /// about it as about a changed call; the other people do not.</summary>
    private Task<CallResult> ChangeHistoryAsync(
        SignedInDevice device, long? seen, Func<IQueryable<Call>, Guid, Task<int>> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return RunAsync([me], async work =>
        {
            await work.Change.RequireSignedInAsync(device).ConfigureAwait(false);
            await CurrentAsync(work, me).ConfigureAwait(false); // The answer contains the present call.
            NexusDbContext database = work.Change.Database;
            await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            if (seen is { } known
                && !await database.Users.AnyAsync(user => user.Id == me && user.Revision == known, CancellationToken.None).ConfigureAwait(false))
            {
                return await ResultAsync(work, device, CallOutcome.HistoryChanged, null).ConfigureAwait(false);
            }

            if (await change(database.Calls, me).ConfigureAwait(false) > 0)
            {
                await work.Change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            }

            return await ResultAsync(work, device, CallOutcome.Done, null).ConfigureAwait(false);
        }, cancellationToken);
    }

    private async Task<(CallOutcome Outcome, Guid? Call)> StartAsync(Work work, SignedInDevice device, StartOrder order, Guid id)
    {
        NexusDbContext database = work.Change.Database;
        Guid me = device.User.Id;
        Call? current = await CurrentAsync(work, me).ConfigureAwait(false); // First: also a repetition must not answer with a call that is over.
        if (await KnownRequestAsync(work, device.DeviceId, order.RequestId).ConfigureAwait(false) is { } known)
        {
            return known.RecipientId == order.Recipient && known.Type == order.Type && known.EndedCallId == order.EndCall
                ? (CallOutcome.Done, known.CallId)
                : (CallOutcome.RequestIdReused, null);
        }

        if (order.Recipient == me
            || !await database.Users.AnyAsync(user => user.Id == order.Recipient && !user.Disabled, CancellationToken.None).ConfigureAwait(false))
        {
            return (CallOutcome.UnknownUser, null);
        }

        if (current is not null)
        {
            if (current.Id == order.EndCall && current.State is CallState.Ready)
            {
                (CallProgress ended, _) = CallRules.Apply(
                    Progress(current), CallAction.HangUp, current.CallerId == me ? CallRole.Caller : CallRole.Recipient, device.DeviceId, work.Change.Now, options.Value);
                await SaveAsync(work, current, ended).ConfigureAwait(false);
            }
            else if (current.CallerId == order.Recipient && current.Type == order.Type && current.State is (CallState.Connecting or CallState.Notified or CallState.Ringing))
            {
                // Both call each other: the second call answers the first.
                (CallProgress accepted, _) = CallRules.Apply(Progress(current), CallAction.Accept, CallRole.Recipient, device.DeviceId, work.Change.Now, options.Value);
                await SaveAsync(work, current, accepted).ConfigureAwait(false);
                Remember(current.Id);
                return (CallOutcome.Done, current.Id);
            }
            else
            {
                return (CallOutcome.InACall, null);
            }
        }

        bool busy = await CurrentAsync(work, order.Recipient).ConfigureAwait(false) is not null;
        CallProgress progress = busy ? CallRules.NewBusy(work.Change.Now) : CallRules.New(work.Change.Now, options.Value);
        Call call = new()
        {
            Id = id,
            Type = order.Type,
            CallerId = me,
            RecipientId = order.Recipient,
            State = progress.State,
            Version = progress.Version,
            CreatedAt = work.Change.Now,
            ChangedAt = work.Change.Now,
            Deadline = progress.Deadline,
            EndedAt = progress.EndedAt,
            CallingDeviceId = busy ? null : device.DeviceId,
        };
        database.Calls.Add(call);
        if (!busy)
        {
            database.ActiveCalls.Add(new ActiveCall { UserId = me, CallId = id });
            database.ActiveCalls.Add(new ActiveCall { UserId = order.Recipient, CallId = id });
        }

        Remember(id);
        await work.ChangedAsync(call, me, order.Recipient).ConfigureAwait(false);
        return (CallOutcome.Done, id);

        void Remember(Guid call) => database.StartRequests.Add(new StartRequest
        {
            DeviceId = device.DeviceId,
            RequestId = order.RequestId,
            CallId = call,
            RecipientId = order.Recipient,
            Type = order.Type,
            EndedCallId = order.EndCall,
        });
    }

    private static async Task<StartRequest?> KnownRequestAsync(Work work, Guid device, Guid requestId)
    {
        NexusDbContext database = work.Change.Database;
        StartRequest? known = await database.StartRequests
            .SingleOrDefaultAsync(row => row.DeviceId == device && row.RequestId == requestId, CancellationToken.None).ConfigureAwait(false);
        if (known is null)
        {
            return null;
        }

        DateTimeOffset forgotten = work.Change.Now - RequestIdLifetime;
        if (!await database.Calls.AnyAsync(call => call.Id == known.CallId && call.EndedAt <= forgotten, CancellationToken.None).ConfigureAwait(false))
        {
            return known;
        }

        database.StartRequests.Remove(known);
        await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return null;
    }

    private static async Task SaveReportAsync(Work work, Guid call, Guid device)
    {
        if (!await work.Change.Database.RingingReports.AnyAsync(row => row.CallId == call && row.DeviceId == device, CancellationToken.None).ConfigureAwait(false))
        {
            work.Change.Database.RingingReports.Add(new RingingReport { CallId = call, DeviceId = device, At = work.Change.Now });
        }
    }

    /// <returns>The call that keeps the user busy, after applying a passed deadline.</returns>
    private static async Task<Call?> CurrentAsync(Work work, Guid user)
    {
        Guid id = await work.Change.Database.ActiveCalls
            .Where(active => active.UserId == user).Select(active => active.CallId)
            .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
        return id == Guid.Empty || await LoadAsync(work, id).ConfigureAwait(false) is not { } call || CallRules.IsFinal(call.State) ? null : call;
    }

    /// <summary>Loads a call with both people locked and applies a passed deadline.</summary>
    /// <param name="work">The running change.</param>
    /// <param name="id">The call.</param>
    /// <param name="participant">Whoever asks for it. Calls of others do not exist for them, so they can
    /// neither lock nor change anything there.</param>
    private static async Task<Call?> LoadAsync(Work work, Guid id, Guid? participant = null)
    {
        Call? call = await work.Change.Database.Calls
            .SingleOrDefaultAsync(row => row.Id == id && (participant == null || row.CallerId == participant || row.RecipientId == participant), CancellationToken.None)
            .ConfigureAwait(false);
        if (call is null)
        {
            return null;
        }

        work.Change.RequireLocked(People(call));
        CallProgress progress = Progress(call);
        CallProgress now = CallRules.AtTime(progress, work.Change.Now);
        if (now != progress)
        {
            await SaveAsync(work, call, now).ConfigureAwait(false);
        }

        return call;
    }

    /// <summary>Both, unless one has been removed since.</summary>
    private static Guid[] People(Call call) => [.. ((Guid?[])[call.CallerId, call.RecipientId]).OfType<Guid>()];

    private static CallProgress Progress(Call call) => new(call.State, call.Version, call.Deadline)
    {
        AcceptingDevice = call.AcceptingDeviceId,
        AcceptedAt = call.AcceptedAt,
        EndedAt = call.EndedAt,
        Failure = call.Failure,
        EndReason = call.EndReason,
    };

    /// <summary>None of the two has wanted it, so a call that is ready says so.</summary>
    private Task EndAsync(Work work, Call call, CallRole role)
    {
        if (call.State is CallState.Ready)
        {
            return SaveAsync(work, call, CallRules.EndReady(Progress(call), CallEndReason.Other, work.Change.Now).Call);
        }

        CallAction action = (role, call.State) switch
        {
            (CallRole.Recipient, CallState.Provisioning) => CallAction.HangUp,
            (CallRole.Caller, _) => CallAction.Cancel,
            _ => CallAction.Decline,
        };
        (CallProgress ended, _) = CallRules.Apply(Progress(call), action, role, Guid.Empty, work.Change.Now, options.Value);
        return SaveAsync(work, call, ended);
    }

    private static async Task SaveAsync(Work work, Call call, CallProgress next)
    {
        // Every end of a ready call ends its meeting too, unless Meety has said that it is over.
        if (call.State is CallState.Ready && next.IsFinal && next.EndReason is not CallEndReason.MeetingOver)
        {
            EndMeeting(work, call.Id, call.MeetingOccurrence);
        }

        if (call.State != next.State)
        {
            call.ChangedAt = work.Change.Now;
        }

        (call.State, call.Version, call.Deadline) = (next.State, next.Version, next.Deadline);
        (call.AcceptingDeviceId, call.AcceptedAt, call.EndedAt) = (next.AcceptingDevice, next.AcceptedAt, next.EndedAt);
        (call.Failure, call.EndReason) = (next.Failure, next.EndReason);
        if (next.IsFinal)
        {
            (call.CallingDeviceId, call.MeetingOccurrence, call.MeetingRequestedAt) = (null, null, null);
            (call.CallerJoined, call.CallerAbsentSince, call.RecipientJoined, call.RecipientAbsentSince) = (false, null, false, null);
            (call.CallerParticipant, call.RecipientParticipant) = (null, null);
            NexusDbContext database = work.Change.Database;
            await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await database.ActiveCalls.Where(active => active.CallId == call.Id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await database.RingingReports.Where(report => report.CallId == call.Id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await work.ChangedAsync(call, People(call)).ConfigureAwait(false);
    }

    private static void EndMeeting(Work work, Guid call, string? occurrence) =>
        work.Change.Database.MeetingEnds.Add(new MeetingEnd
        {
            Reference = MeetingEnd.ReferenceOf(call),
            Occurrence = occurrence,
            CreatedAt = work.Change.Now,
            NextAttemptAt = work.Change.Now,
        });

    private static async Task<CallResult> ResultAsync(Work work, SignedInDevice device, CallOutcome outcome, Guid? call)
    {
        NexusDbContext database = work.Change.Database;
        await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return new CallResult(
            outcome,
            await database.SituationAsync(device.User.Id, device.DeviceId, CancellationToken.None).ConfigureAwait(false),
            call is { } id ? await database.CallAsync(id, device.User.Id, device.DeviceId, CancellationToken.None).ConfigureAwait(false) : null);
    }

    private bool IsOver(CallView call) => call.Deadline <= time.GetUtcNow();

    private async Task<T> ReadAsync<T>(Func<NexusDbContext, Task<T>> read, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await read(database).ConfigureAwait(false);
        }
    }

    private async Task<T> RunAsync<T>(IEnumerable<Guid> users, Func<Work, Task<T>> work, CancellationToken cancellationToken, Ownership? during = null)
    {
        Work? done = null;
        T result = await changes.RunAsync(users, change => work(done = new Work(change)), cancellationToken, during).ConfigureAwait(false);
        foreach (CallNews news in done!.Changed)
        {
            CallChanged(logger, news.Id, news.State);
            news.Measure();
        }

        return result;
    }

    /// <summary>A change of a call that was saved.</summary>
    /// <param name="Id">Of the call.</param>
    /// <param name="Type">Of the call.</param>
    /// <param name="State">The new one.</param>
    /// <param name="Age">Since the call was started.</param>
    private sealed record CallNews(Guid Id, CallType Type, CallState State, TimeSpan Age)
    {
        public void Measure()
        {
            Activity.Current?.SetTag(Traces.CallId, Id);
            Activity.Current?.SetTag(Traces.CallState, State.ToString());
            if (State is CallState.Ringing)
            {
                Metrics.TimeToRinging.Record(Age.TotalSeconds);
            }
            else if (CallRules.IsFinal(State))
            {
                Metrics.CallsEnded.Add(1, new("type", Type.ToString()), new("outcome", State.ToString()));
            }
        }
    }

    /// <summary>One run of a change, with what it has changed so far.</summary>
    private sealed class Work(Change change)
    {
        public Change Change { get; } = change;

        public List<CallNews> Changed { get; } = [];

        /// <summary>Both people get a new revision, so that their clients know to look again.</summary>
        public async Task ChangedAsync(Call call, params Guid[] people)
        {
            Changed.Add(new CallNews(call.Id, call.Type, call.State, Change.Now - call.CreatedAt));
            await Change.RaiseRevisionsAsync(people).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 3000, Level = LogLevel.Information, Message = "Call {CallId} is now {State}")]
    private static partial void CallChanged(ILogger logger, Guid callId, CallState state);
}

/// <summary>A device may enter the meeting of its call.</summary>
/// <param name="Type">The call's type.</param>
/// <param name="Role">The device user's side.</param>
/// <param name="Additional">The party is in the meeting already, as far as Nexus has seen, from whichever device.</param>
internal sealed record MeetingEntry(CallType Type, CallRole Role, bool Additional);
