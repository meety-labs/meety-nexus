using Meety.Nexus.Server.Files;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Messaging;

/// <summary>The file store of attachments, once it is known to belong to this database. Until then, and whenever it cannot
/// be used, files are unavailable and nothing is written to or deleted from it; messages go on without them.</summary>
/// <remarks>The database and the store each keep the ID of the installation (<see cref="FileStoreIdentity"/> and the
/// store's marker). A new pair gets a new ID; a database without one takes the store's; a store without one takes the
/// database's only while it is empty. Any other difference means that they do not belong together, for example a test
/// database with the store of another installation: then the store is left alone.</remarks>
public sealed partial class AttachmentStore(
    IFileStore store, Changes changes, IOptions<AttachmentOptions> options, TimeProvider time, ILogger<AttachmentStore> logger) : IDisposable
{
    /// <summary>How soon a request checks again a store that could not be used.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(15);

    private const long NeverChecked = long.MinValue;

    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile string? _problem = "The file store has not been checked yet.";
    private long _checkedAt = NeverChecked;

    public IFileStore Files => store;

    /// <summary>Switched on, and the store belongs to this database.</summary>
    public bool Available => options.Value.Enabled && _problem is null;

    /// <summary>Why the store cannot be used; <c>null</c> if it can.</summary>
    public string? Problem => options.Value.Enabled ? _problem : null;

    /// <summary>Whether the store can be used, checking it first if that was not done or failed a while ago. Not inside a
    /// change: the check makes one of its own.</summary>
    public async Task<bool> ReadyAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled || _problem is null)
        {
            return Available;
        }

        long checkedAt = Interlocked.Read(ref _checkedAt);
        if (checkedAt == NeverChecked || time.GetElapsedTime(checkedAt) >= RetryAfter)
        {
            await CheckAsync(cancellationToken).ConfigureAwait(false);
        }

        return Available;
    }

    /// <summary>Checks the store against the database, writing what is missing, and removes cut-off writes.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await CheckOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _checkedAt, time.GetTimestamp());
            _checking.Release();
        }
    }

    public void Dispose() => _checking.Dispose();

    private async Task CheckOnceAsync(CancellationToken cancellationToken)
    {

        string? problem;
        try
        {
            problem = await MatchAsync(cancellationToken).ConfigureAwait(false);
            if (problem is null)
            {
                await store.RemoveLeftoversAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = $"The file store cannot be used: {exception.Message}";
        }

        if (problem != _problem)
        {
            if (problem is null)
            {
                StoreUsable(logger);
            }
            else
            {
                StoreUnusable(logger, problem);
            }
        }

        _problem = problem;
    }

    private async Task<string?> MatchAsync(CancellationToken cancellationToken)
    {
        Guid? marked = await store.ReadMarkerAsync(cancellationToken).ConfigureAwait(false);
        Guid recorded = await changes.RunAsync([], async change =>
        {
            FileStoreIdentity? identity = await change.Database.FileStoreIdentities.FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (identity is not null)
            {
                return identity.Installation;
            }

            Guid installation = marked ?? Guid.NewGuid();
            change.Database.FileStoreIdentities.Add(new FileStoreIdentity { Installation = installation, CreatedAt = change.Now });
            return installation;
        }, cancellationToken).ConfigureAwait(false);

        if (marked == recorded)
        {
            return null;
        }

        if (marked is not null)
        {
            return "The file store belongs to another installation.";
        }

        if (!await store.IsEmptyAsync(cancellationToken).ConfigureAwait(false))
        {
            return "The file store holds files but has no marker of this installation.";
        }

        // The database is first, so a crash between the two leaves a store without marker, which this repairs.
        await store.WriteMarkerAsync(recorded, cancellationToken).ConfigureAwait(false);
        return null;
    }

    [LoggerMessage(EventId = 2030, Level = LogLevel.Information, Message = "The file store is in use")]
    private static partial void StoreUsable(ILogger logger);

    [LoggerMessage(EventId = 2031, Level = LogLevel.Error, Message = "Files are unavailable: {Problem}")]
    private static partial void StoreUnusable(ILogger logger, string problem);
}
