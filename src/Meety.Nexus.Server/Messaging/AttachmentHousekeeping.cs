using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Keeps the file store in step with the database, once a minute: uploads that were cut off or never sent, and files
/// whose message, conversation or uploader went, become <see cref="AttachmentState.Deleting"/>; then their bytes are deleted
/// and after them their rows. Every step can be repeated, so a crash anywhere is repaired by the next round. Nothing is
/// written to the store while it does not belong to this database.</summary>
public sealed partial class AttachmentHousekeeping(
    AttachmentStore store, Changes changes, DatabaseOwner owner, IOptions<AttachmentOptions> options, ILogger<AttachmentHousekeeping> logger)
    : BackgroundService
{
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(1);

    /// <summary>An upload that took longer than this was cut off.</summary>
    private static readonly TimeSpan UploadTime = TimeSpan.FromHours(1);

    private const int Batch = 100;

    /// <summary>Batches in one round at most, so that one round stays short.</summary>
    private const int Batches = 20;

    /// <summary>One round: the check of the store, the states, then the deletions.</summary>
    internal async Task CleanAsync(CancellationToken cancellationToken)
    {
        await store.CheckAsync(cancellationToken).ConfigureAwait(false);
        await MarkAsync(cancellationToken).ConfigureAwait(false);
        if (store.Available)
        {
            await DeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using PeriodicTimer timer = new(Round);
        try
        {
            do
            {
#pragma warning disable CA1031 // A database or a store that is away must not end the timer.
                try
                {
                    if (owner.Current is not null)
                    {
                        await CleanAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    CannotClean(logger, exception);
                }
#pragma warning restore CA1031
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Files that are to go: their state says so, in the database only.</summary>
    private Task<int> MarkAsync(CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        DateTimeOffset cutOff = change.Now - UploadTime;
        DateTimeOffset unsent = change.Now - TimeSpan.FromHours(options.Value.UnsentHours);
        return await change.Database.Attachments
            .Where(file =>
                (file.State == AttachmentState.Uploading && (file.StateSince < cutOff || file.ConversationId == null || file.UploaderId == null))
                || ((file.State == AttachmentState.Ready || file.State == AttachmentState.Lost)
                    && (file.ConversationId == null
                        || (file.AttachedAt == null && (file.CreatedAt < unsent || file.UploaderId == null))
                        || (file.AttachedAt != null && file.MessageId == null))))
            .ExecuteUpdateAsync(set => set.SetProperty(file => file.State, AttachmentState.Deleting).SetProperty(file => file.StateSince, change.Now),
                CancellationToken.None).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary>The bytes first, then the row: a row without bytes is harmless, bytes without a row are not.</summary>
    private async Task DeleteAsync(CancellationToken cancellationToken)
    {
        for (int round = 0; round < Batches; round++)
        {
            var batch = await changes.RunAsync([], change => change.Database.Attachments
                .Where(file => file.State == AttachmentState.Deleting)
                .OrderBy(file => file.StateSince)
                .Select(file => new { file.Id, file.StorageKey })
                .Take(Batch)
                .ToListAsync(CancellationToken.None), cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return;
            }

            foreach (var file in batch)
            {
                await store.Files.DeleteAsync(file.StorageKey, cancellationToken).ConfigureAwait(false);
            }

            Guid[] ids = [.. batch.Select(file => file.Id)];
            int deleted = await changes.RunAsync([], change => change.Database.Attachments
                .Where(file => ids.Contains(file.Id) && file.State == AttachmentState.Deleting)
                .ExecuteDeleteAsync(CancellationToken.None), cancellationToken).ConfigureAwait(false);
            Metrics.AttachmentsDeleted.Add(deleted);
            if (batch.Count < Batch)
            {
                return;
            }
        }
    }

    [LoggerMessage(EventId = 2034, Level = LogLevel.Warning, Message = "Files cannot be cleaned up at the moment; trying again later")]
    private static partial void CannotClean(ILogger logger, Exception exception);
}
