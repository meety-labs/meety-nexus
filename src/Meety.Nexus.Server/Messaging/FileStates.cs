using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Messaging;

/// <summary>A sent file whose bytes the store lost, or has again. Either is a change of its message, so that the members hear
/// of it with the next <c>conversations</c> event.</summary>
public sealed partial class FileStates(ConversationAccess access, ILogger<FileStates> logger)
{
    /// <summary>The store does not have the bytes any more: the file stays, as lost.</summary>
    /// <returns>Whether it was ready and is lost now.</returns>
    public async Task<bool> MarkLostAsync(Attachment file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        bool marked = await MoveAsync(file, AttachmentState.Ready, AttachmentState.Lost, cancellationToken).ConfigureAwait(false);
        if (marked)
        {
            Metrics.AttachmentsLost.Add(1);
            Lost(logger, file.Id);
        }

        return marked;
    }

    /// <summary>The store has the bytes of a lost file again, for example after they were put back: it is ready.</summary>
    /// <returns>Whether it was lost and is ready now.</returns>
    public async Task<bool> MarkFoundAsync(Attachment file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        bool marked = await MoveAsync(file, AttachmentState.Lost, AttachmentState.Ready, cancellationToken).ConfigureAwait(false);
        if (marked)
        {
            Found(logger, file.Id);
        }

        return marked;
    }

    private async Task<bool> MoveAsync(Attachment file, AttachmentState from, AttachmentState to, CancellationToken cancellationToken)
    {
        if (file.ConversationId is not { } conversation)
        {
            return false; // Without its conversation it goes anyway.
        }

        bool moved = false;
        await access.AsSystemAsync(conversation, async scope =>
        {
            DateTimeOffset now = scope.Change.Now;
            moved = await scope.Database.Attachments.Where(row => row.Id == file.Id && row.State == from)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.State, to).SetProperty(row => row.StateSince, now)
                    .SetProperty(row => row.VerifiedAt, to == AttachmentState.Ready ? now : (DateTimeOffset?)null), CancellationToken.None)
                .ConfigureAwait(false) == 1;
            if (moved && file.MessageId is { } messageId)
            {
                long version = scope.Advance();
                await scope.Database.Messages.Where(row => row.Id == messageId)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.ChangedIn, version), CancellationToken.None).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        return moved;
    }

    [LoggerMessage(EventId = 2032, Level = LogLevel.Warning, Message = "The file {Id} is lost: the file store does not have it")]
    private static partial void Lost(ILogger logger, Guid id);

    [LoggerMessage(EventId = 2035, Level = LogLevel.Information, Message = "The file {Id} is found again in the file store")]
    private static partial void Found(ILogger logger, Guid id);
}
