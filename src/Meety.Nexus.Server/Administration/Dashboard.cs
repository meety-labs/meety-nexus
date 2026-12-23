using System.Diagnostics;
using System.Globalization;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Administration;

/// <summary>How the installation is doing. A part that cannot be determined is <c>null</c>, never zero, and does not
/// hide the others.</summary>
/// <param name="Server">The process itself.</param>
/// <param name="Database">PostgreSQL.</param>
/// <param name="Accounts">Users and devices.</param>
/// <param name="Calls">Present and past ones.</param>
/// <param name="Meety">As far as Nexus knows. It does not know who is in a meeting.</param>
/// <param name="Mail">The mail server.</param>
/// <param name="Conversations">How many there are, and how many are in a state that Nexus no longer leaves behind.</param>
public sealed record Status(
    ServerStatus Server, DatabaseStatus? Database, AccountStatus? Accounts, CallStatus? Calls, MeetyStatus? Meety, MailStatus Mail,
    ConversationStatus? Conversations);

/// <param name="Groups">All groups.</param>
/// <param name="Direct">All conversations between two people.</param>
/// <param name="GroupsWithoutOwner">Groups with members but no owner: left behind by deleted accounts before 0.5.0. Nobody
/// can add members, rename them or make somebody owner.</param>
/// <param name="WithoutMembers">Conversations that nobody can read any more, with their messages and files: left behind when
/// the accounts of all members were deleted before 0.5.0. Nothing removes them on its own.</param>
public sealed record ConversationStatus(int Groups, int Direct, int GroupsWithoutOwner, int WithoutMembers);

/// <param name="On">A mail server is set.</param>
/// <param name="LastSentAt">Since the start of Nexus; <c>null</c> if there was none.</param>
/// <param name="LastFailure">Since the start of Nexus; <c>null</c> if there was none.</param>
public sealed record MailStatus(bool On, DateTimeOffset? LastSentAt, LastMailFailure? LastFailure);

/// <param name="Version">Of Nexus.</param>
/// <param name="Commit">Of the build; <c>null</c> if unknown.</param>
/// <param name="StartedAt">When the server started.</param>
/// <param name="Ready">Whether it can change the database, so that calls work.</param>
/// <param name="ProcessorPercent">Of all processors, since the last look.</param>
/// <param name="MemoryBytes">In use.</param>
/// <param name="MemoryLimitBytes">Of the container; <c>null</c> if there is none.</param>
/// <param name="OpenStreams">Event streams, one per open tab or program.</param>
public sealed record ServerStatus(
    string Version, string? Commit, DateTimeOffset StartedAt, bool Ready, double? ProcessorPercent, long MemoryBytes, long? MemoryLimitBytes, int OpenStreams);

/// <param name="AnswerMilliseconds">How long a simple question took.</param>
/// <param name="Version">Of PostgreSQL.</param>
/// <param name="SizeBytes">Of the database.</param>
/// <param name="Connections">That the PostgreSQL server has open, also for others.</param>
/// <param name="MaxConnections">That it allows.</param>
/// <param name="CheckedAt">When Nexus asked.</param>
public sealed record DatabaseStatus(double AnswerMilliseconds, string Version, long SizeBytes, int Connections, int MaxConnections, DateTimeOffset CheckedAt);

/// <param name="Users">That are active.</param>
/// <param name="DisabledUsers">That cannot sign in.</param>
/// <param name="Devices">That are signed in.</param>
/// <param name="ConnectedDevices">With an open event stream. It does not say that somebody looks at them.</param>
/// <param name="RemovedUsers">Deleted accounts, kept without anything personal so that their messages keep an author.</param>
public sealed record AccountStatus(int Users, int DisabledUsers, int Devices, int ConnectedDevices, int RemovedUsers);

/// <param name="Current">That are not over, the oldest first, at most 100.</param>
/// <param name="CurrentCount">How many there are.</param>
/// <param name="LastDay">Outcomes of the last 24 hours.</param>
/// <param name="LastWeek">Outcomes of the last 7 days.</param>
public sealed record CallStatus(IReadOnlyList<CurrentCall> Current, int CurrentCount, IReadOnlyList<OutcomeCount> LastDay, IReadOnlyList<OutcomeCount> LastWeek);

/// <param name="Id">The beginning of the ID, as it is in the log.</param>
/// <param name="Caller">Display name.</param>
/// <param name="Recipient">Display name.</param>
/// <param name="Type">Audio or video.</param>
/// <param name="State">The present one. <c>ready</c> means that there is a link, not that anybody is in the meeting.</param>
/// <param name="StartedAt">When the call was started.</param>
public sealed record CurrentCall(string Id, string Caller, string Recipient, CallType Type, CallState State, DateTimeOffset StartedAt);

/// <param name="Outcome">How the calls ended.</param>
/// <param name="Count">How many.</param>
public sealed record OutcomeCount(CallState Outcome, int Count);

/// <param name="Reachable">It answered Nexus. That says nothing about sound and video.</param>
/// <param name="IntegrationApi">Whether it accepts requests for meetings; <c>null</c> if unknown.</param>
/// <param name="Version">Of Meety; <c>null</c> if unknown.</param>
/// <param name="UpdateTo">If Meety is too old for this Nexus: the first version that is not. Otherwise <c>null</c>.</param>
/// <param name="CheckedAt">When Nexus asked.</param>
/// <param name="LastRequest">Since the start of Nexus; <c>null</c> if there was none.</param>
public sealed record MeetyStatus(bool Reachable, bool? IntegrationApi, string? Version, string? UpdateTo, DateTimeOffset CheckedAt, LastMeetingRequest? LastRequest);

/// <summary>Collects the status. However many administrators are looking, each value is determined only every few
/// seconds.</summary>
public sealed partial class Dashboard : IDisposable
{
    private const int MaxCalls = 100;
    private const string MemoryLimitFile = "/sys/fs/cgroup/memory.max";
    private static readonly TimeSpan Cheap = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Expensive = TimeSpan.FromSeconds(10);

    private readonly IDbContextFactory<NexusDbContext> _contexts;
    private readonly DatabaseOwner _owner;
    private readonly Subscriptions _streams;
    private readonly MeetyClient _meety;
    private readonly Mailer _mailer;
    private readonly TimeProvider _time;
    private readonly ILogger<Dashboard> _logger;
    private readonly Kept<ServerStatus> _server;
    private readonly Kept<DatabaseStatus> _database;
    private readonly Kept<AccountStatus> _accounts;
    private readonly Kept<(IReadOnlyList<CurrentCall> Calls, int Count)?> _current;
    private readonly Kept<(IReadOnlyList<OutcomeCount> Day, IReadOnlyList<OutcomeCount> Week)?> _outcomes;
    private readonly Kept<MeetyState> _meetyState;
    private readonly Kept<ConversationStatus> _conversations;
    private (long At, TimeSpan Used)? _processor;

    public Dashboard(
        IDbContextFactory<NexusDbContext> contexts, DatabaseOwner owner, Subscriptions streams, MeetyClient meety, Mailer mailer, TimeProvider time, ILogger<Dashboard> logger)
    {
        (_contexts, _owner, _streams, _meety, _mailer, _time, _logger) = (contexts, owner, streams, meety, mailer, time, logger);
        _server = new(Cheap, () => Task.FromResult<ServerStatus?>(Server()));
        _database = new(Expensive, () => ReadAsync("database", DatabaseAsync));
        _accounts = new(Cheap, () => ReadAsync("accounts", AccountsAsync));
        _current = new(Cheap, () => ReadAsync<(IReadOnlyList<CurrentCall>, int)?>("calls", async database => await CurrentAsync(database).ConfigureAwait(false)));
        _outcomes = new(Expensive, () => ReadAsync<(IReadOnlyList<OutcomeCount>, IReadOnlyList<OutcomeCount>)?>("outcomes", async database => await OutcomesAsync(database).ConfigureAwait(false)));
        _meetyState = new(Expensive, async () => await _meety.CheckAsync(CancellationToken.None).ConfigureAwait(false));
        _conversations = new(Expensive, () => ReadAsync("conversations", ConversationsAsync));
    }

    public async Task<Status> LookAsync()
    {
        // At the same time: one that has to wait does not hold up the others.
        Task<ServerStatus?> server = _server.GetAsync();
        Task<DatabaseStatus?> database = _database.GetAsync();
        Task<AccountStatus?> accounts = _accounts.GetAsync();
        Task<(IReadOnlyList<CurrentCall> Calls, int Count)?> current = _current.GetAsync();
        Task<(IReadOnlyList<OutcomeCount> Day, IReadOnlyList<OutcomeCount> Week)?> outcomes = _outcomes.GetAsync();
        Task<ConversationStatus?> conversations = _conversations.GetAsync();
        MeetyState? meety = await _meetyState.GetAsync().ConfigureAwait(false);
        return new Status(
            (await server.ConfigureAwait(false))!,
            await database.ConfigureAwait(false),
            await accounts.ConfigureAwait(false),
            await current.ConfigureAwait(false) is var (calls, count) && await outcomes.ConfigureAwait(false) is var (day, week) ? new CallStatus(calls, count, day, week) : null,
            meety is null ? null : new MeetyStatus(
                meety.Reachable, meety.IntegrationApi, meety.Version, MeetyVersion.IsTooOld(meety.Version) ? MeetyVersion.Oldest : null, meety.CheckedAt, _meety.LastRequest),
            new MailStatus(_mailer.IsOn, _mailer.LastSentAt, _mailer.LastFailure),
            await conversations.ConfigureAwait(false));
    }

    public void Dispose()
    {
        _server.Dispose();
        _database.Dispose();
        _accounts.Dispose();
        _current.Dispose();
        _outcomes.Dispose();
        _meetyState.Dispose();
        _conversations.Dispose();
    }

    private static async Task<ConversationStatus?> ConversationsAsync(NexusDbContext database) => new(
        await database.Conversations.CountAsync(conversation => conversation.Kind == ConversationKind.Group).ConfigureAwait(false),
        await database.Conversations.CountAsync(conversation => conversation.Kind == ConversationKind.Direct).ConfigureAwait(false),
        await database.Conversations.CountAsync(conversation => conversation.Kind == ConversationKind.Group
            && database.ConversationMembers.Any(member => member.ConversationId == conversation.Id)
            && !database.ConversationMembers.Any(member => member.ConversationId == conversation.Id && member.Role == MemberRole.Owner)).ConfigureAwait(false),
        await database.Conversations.CountAsync(conversation => !database.ConversationMembers.Any(member => member.ConversationId == conversation.Id))
            .ConfigureAwait(false));

    private static async Task<(IReadOnlyList<CurrentCall> Calls, int Count)> CurrentAsync(NexusDbContext database)
    {
        IQueryable<Call> open = database.Calls.Where(call => call.Deadline != null);
        var found = await (
            from call in open
            join caller in database.Users on call.CallerId equals (Guid?)caller.Id
            join recipient in database.Users on call.RecipientId equals (Guid?)recipient.Id
            orderby call.CreatedAt
            select new { call.Id, Caller = caller.DisplayName, Recipient = recipient.DisplayName, call.Type, call.State, call.CreatedAt })
            .Take(MaxCalls).ToListAsync().ConfigureAwait(false);
        int count = found.Count < MaxCalls ? found.Count : await open.CountAsync().ConfigureAwait(false);
        return ([.. found.Select(call => new CurrentCall(call.Id.ToString()[..8], call.Caller, call.Recipient, call.Type, call.State, call.CreatedAt))], count);
    }

    private async Task<AccountStatus?> AccountsAsync(NexusDbContext database)
    {
        int disabled = await database.Users.CountAsync(user => user.Disabled).ConfigureAwait(false);
        return new AccountStatus(
            await database.Users.CountAsync().ConfigureAwait(false) - disabled,
            disabled,
            await database.Devices.CountAsync().ConfigureAwait(false),
            _streams.Devices.Count,
            await database.Users.IgnoreQueryFilters().CountAsync(user => user.RemovedAt != null).ConfigureAwait(false));
    }

    private async Task<(IReadOnlyList<OutcomeCount> Day, IReadOnlyList<OutcomeCount> Week)> OutcomesAsync(NexusDbContext database)
    {
        DateTimeOffset now = _time.GetUtcNow();
        return (await SinceAsync(now.AddDays(-1)).ConfigureAwait(false), await SinceAsync(now.AddDays(-7)).ConfigureAwait(false));

        async Task<IReadOnlyList<OutcomeCount>> SinceAsync(DateTimeOffset since) =>
            [.. (await database.Calls.Where(call => call.EndedAt >= since).GroupBy(call => call.State).Select(group => new { group.Key, Count = group.Count() })
                .ToListAsync().ConfigureAwait(false)).OrderBy(group => group.Key).Select(group => new OutcomeCount(group.Key, group.Count))];
    }

    private async Task<DatabaseStatus?> DatabaseAsync(NexusDbContext database)
    {
        await database.Database.OpenConnectionAsync().ConfigureAwait(false);
        long asked = Stopwatch.GetTimestamp();
        await database.Database.ExecuteSqlAsync($"SELECT 1").ConfigureAwait(false);
        double milliseconds = Math.Round(Stopwatch.GetElapsedTime(asked).TotalMilliseconds, 1);
        DatabaseFacts facts = await database.Database.SqlQuery<DatabaseFacts>($"""
            SELECT split_part(current_setting('server_version'), ' ', 1) AS "Version", pg_database_size(current_database()) AS "Size",
                (SELECT count(*)::int FROM pg_stat_activity WHERE backend_type = 'client backend') AS "Connections",
                current_setting('max_connections')::int AS "MaxConnections"
            """).SingleAsync().ConfigureAwait(false);
        return new DatabaseStatus(milliseconds, facts.Version, facts.Size, facts.Connections, facts.MaxConnections, _time.GetUtcNow());
    }

    private ServerStatus Server()
    {
        using Process process = Process.GetCurrentProcess();
        return new ServerStatus(
            ComponentIdentity.Current.Version,
            ComponentIdentity.Current.Commit,
            new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero),
            _owner.Current is not null,
            Processor(process.TotalProcessorTime),
            Environment.WorkingSet,
            MemoryLimit(),
            _streams.Count);
    }

    /// <returns><c>null</c> the first time, because there is nothing to compare with.</returns>
    private double? Processor(TimeSpan used)
    {
        long now = Stopwatch.GetTimestamp();
        double? percent = _processor is var (at, before)
            ? Math.Round(100 * (used - before).TotalSeconds / Stopwatch.GetElapsedTime(at, now).TotalSeconds / Environment.ProcessorCount, 1)
            : null;
        _processor = (now, used);
        return percent;
    }

    private static long? MemoryLimit()
    {
        try
        {
            return File.Exists(MemoryLimitFile) && long.TryParse(File.ReadAllText(MemoryLimitFile).Trim(), CultureInfo.InvariantCulture, out long limit) ? limit : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<T?> ReadAsync<T>(string part, Func<NexusDbContext, Task<T?>> read)
    {
#pragma warning disable CA1031 // Whatever is wrong with one part, the others are shown.
        try
        {
            NexusDbContext database = await _contexts.CreateDbContextAsync().ConfigureAwait(false);
            await using (database.ConfigureAwait(false))
            {
                return await read(database).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            NotAvailable(_logger, part, exception);
            return default;
        }
#pragma warning restore CA1031
    }

    private sealed record DatabaseFacts(string Version, long Size, int Connections, int MaxConnections);

    /// <summary>A value that is determined anew when it is older than that. Whoever asks meanwhile waits for the same one.</summary>
    private sealed class Kept<T>(TimeSpan fresh, Func<Task<T?>> determine) : IDisposable
    {
        private readonly SemaphoreSlim _one = new(1, 1);
        private T? _value;
        private long? _at;

        public async Task<T?> GetAsync()
        {
            await _one.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_at is not { } at || Stopwatch.GetElapsedTime(at) >= fresh)
                {
                    _value = await determine().ConfigureAwait(false);
                    _at = Stopwatch.GetTimestamp();
                }

                return _value;
            }
            finally
            {
                _one.Release();
            }
        }

        public void Dispose() => _one.Dispose();
    }

    [LoggerMessage(EventId = 2220, Level = LogLevel.Warning, Message = "The dashboard cannot show the part {Part} at the moment")]
    private static partial void NotAvailable(ILogger logger, string part, Exception exception);
}
