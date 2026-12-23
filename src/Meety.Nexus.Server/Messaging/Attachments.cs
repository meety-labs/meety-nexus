using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Files;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Messaging;

/// <summary>A file to send to a client: what it is, and its bytes. The content can seek, for ranges; the caller disposes it.</summary>
public sealed record AttachmentDownload(string Name, string ContentType, long Size, byte[] Sha256, Stream Content)
{
    public bool MayShowInline => AttachmentContent.MayShowInline(ContentType);
}

/// <summary>What a user may upload.</summary>
public sealed record AttachmentLimits(long MaxFileBytes, int MaxPerMessage, long QuotaBytes);

/// <summary>Files in conversations: uploaded by members, sent with a message, downloaded by those who see the message. The
/// row of a file is committed before its bytes reach the store and removed only after them (see <see cref="Attachment"/>);
/// the two short changes never wrap the transfer. What a crash leaves behind is cleared by
/// <see cref="AttachmentHousekeeping"/>.</summary>
public sealed partial class Attachments(
    ConversationAccess access, Changes changes, AttachmentStore store, FileStates states, IAttachmentPolicy policy,
    IUploadTransform transform, IOptions<AttachmentOptions> options, ILogger<Attachments> logger)
{
    private AttachmentOptions Settings => options.Value;

    /// <summary>Switched on; the store may still be unavailable for a while.</summary>
    public bool IsOn => Settings.Enabled;

    public AttachmentLimits Limits => new(Settings.MaxFileBytes, Settings.MaxPerMessage, Settings.QuotaPerUserBytes);

    /// <summary>Stores a file for the own user to send in a conversation. The bytes are measured on their way: more than allowed
    /// stops the upload at once. The name is already cleaned with <see cref="AttachmentContent.CleanName"/>; the declared size
    /// is what the client announced, if anything.</summary>
    public async Task<(ConversationOutcome Outcome, AttachmentView? File, string? Refusal)> UploadAsync(
        SignedInDevice device, Guid id, string name, string? declaredType, long? declaredSize, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(content);
        if (!await store.ReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return (ConversationOutcome.FilesUnavailable, null, null);
        }

        if (declaredSize > Settings.MaxFileBytes)
        {
            return (ConversationOutcome.FileTooLarge, null, null);
        }

        UploadFacts facts = new(device.User.Id, id, name, declaredType, declaredSize);
        if ((await policy.BeforeAsync(facts, cancellationToken).ConfigureAwait(false)).Refusal is { } before)
        {
            return (ConversationOutcome.AttachmentRefused, null, before);
        }

        long reserved = declaredSize ?? Settings.MaxFileBytes;
        if (!store.Files.HasRoomFor(reserved))
        {
            return (ConversationOutcome.NoRoom, null, null);
        }

        Attachment? row = null;
        bool removeLocation = false;
        ConversationOutcome begun = await access.AsMemberAsync(device, id, [], async scope =>
        {
            Guid me = scope.Me.UserId;
            removeLocation = await scope.Database.Users.Where(user => user.Id == me).Select(user => user.RemovesPhotoLocation)
                .SingleAsync(CancellationToken.None).ConfigureAwait(false);
            long used = await scope.Database.Attachments
                .Where(file => file.UploaderId == me && (file.State == AttachmentState.Uploading || file.State == AttachmentState.Ready))
                .SumAsync(file => file.Size, CancellationToken.None).ConfigureAwait(false);
            if (used + reserved > Settings.QuotaPerUserBytes)
            {
                return ConversationOutcome.QuotaExceeded;
            }

            Guid fileId = Guid.CreateVersion7();
            row = new Attachment
            {
                Id = fileId,
                ConversationId = id,
                UploaderId = me,
                State = AttachmentState.Uploading,
                StateSince = scope.Change.Now,
                Name = name,
                ContentType = AttachmentContent.Unknown,
                Size = reserved,
                StorageKey = KeyOf(fileId),
                CreatedAt = scope.Change.Now,
            };
            scope.Database.Attachments.Add(row);
            return ConversationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
        if (begun != ConversationOutcome.Done || row is null)
        {
            return (begun, null, null);
        }

        return await StoreAsync(row, facts with { RemoveLocation = removeLocation }, content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether the location is removed from the photos of the own user.</summary>
    public async Task<bool> RemovesPhotoLocationAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return await access.ReadAsync(async database => await database.Users.Where(user => user.Id == device.User.Id)
            .Select(user => (bool?)user.RemovesPhotoLocation).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false) ?? throw new SignedOutException();
    }

    /// <summary>For the uploads from now on. The own devices learn of it with a new revision.</summary>
    public Task SetRemovesPhotoLocationAsync(SignedInDevice device, bool remove, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (await change.Database.Users.Where(user => user.Id == me && user.RemovesPhotoLocation != remove)
                .ExecuteUpdateAsync(set => set.SetProperty(user => user.RemovesPhotoLocation, remove), CancellationToken.None).ConfigureAwait(false) > 0)
            {
                await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>A file of a message that the own user sees, or an own file not sent yet.</summary>
    public async Task<(ConversationOutcome Outcome, AttachmentDownload? File)> OpenAsync(
        SignedInDevice device, Guid id, Guid fileId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!await store.ReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return (ConversationOutcome.FilesUnavailable, null);
        }

        Guid me = device.User.Id;
        (bool member, Attachment? found) = await access.ReadAsync(database => FindVisibleAsync(database, me, id, fileId, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (!member)
        {
            return (ConversationOutcome.NotFound, null);
        }

        switch (found?.State)
        {
            case AttachmentState.Ready:
                break;
            case AttachmentState.Lost:
                return (ConversationOutcome.AttachmentLost, null);
            default:
                return (ConversationOutcome.AttachmentNotFound, null);
        }

        Stream? content = await store.Files.OpenReadAsync(found.StorageKey, cancellationToken).ConfigureAwait(false);
        if (content is null)
        {
            await states.MarkLostAsync(found, cancellationToken).ConfigureAwait(false);
            return (ConversationOutcome.AttachmentLost, null);
        }

        return (ConversationOutcome.Done, new AttachmentDownload(found.Name, found.ContentType, found.Size, found.Sha256 ?? [], content));
    }

    /// <summary>Takes back an own file that was not sent; its bytes go with the next housekeeping.</summary>
    public Task<ConversationOutcome> RemoveUnsentAsync(SignedInDevice device, Guid id, Guid fileId, CancellationToken cancellationToken) =>
        access.AsMemberAsync(device, id, [], async scope =>
        {
            Guid me = scope.Me.UserId;
            int removed = await scope.Database.Attachments
                .Where(file => file.Id == fileId && file.ConversationId == id && file.UploaderId == me && file.AttachedAt == null
                    && (file.State == AttachmentState.Uploading || file.State == AttachmentState.Ready))
                .ExecuteUpdateAsync(set => set.SetProperty(file => file.State, AttachmentState.Deleting).SetProperty(file => file.StateSince, scope.Change.Now),
                    CancellationToken.None).ConfigureAwait(false);
            return removed == 1 ? ConversationOutcome.Done : ConversationOutcome.AttachmentNotFound;
        }, cancellationToken);

    /// <summary>In the change of a new message, before anything else changes: its files must be own ones, ready, not sent, of
    /// this conversation. They are tied to the message when the change is saved.</summary>
    /// <remarks>The rows stay locked until then. A row that housekeeping took away meanwhile no longer meets the condition
    /// when the lock is granted, so the message is refused rather than sent with a file that is about to go.</remarks>
    internal async Task<ConversationOutcome> AttachAsync(MemberScope scope, Guid messageId, IReadOnlyCollection<Guid> files)
    {
        if (files.Count == 0)
        {
            return ConversationOutcome.Done;
        }

        if (!store.Available)
        {
            return ConversationOutcome.FilesUnavailable;
        }

        if (files.Count > Settings.MaxPerMessage)
        {
            return ConversationOutcome.TooManyAttachments;
        }

        Guid me = scope.Me.UserId;
        Guid conversation = scope.Conversation.Id;
        Guid[] ids = [.. files];
        string ready = NexusDbContext.StoredWord(AttachmentState.Ready);

        // The whole condition is in the locking query: PostgreSQL checks it again on the newest row after waiting.
        List<Attachment> rows = await scope.Database.Attachments.FromSql($"""
            SELECT * FROM attachments
            WHERE id = ANY ({ids}) AND conversation_id = {conversation} AND uploader_id = {me}
              AND state = {ready} AND attached_at IS NULL
            FOR UPDATE
            """).AsTracking().ToListAsync(CancellationToken.None).ConfigureAwait(false);
        if (rows.Count != files.Count)
        {
            return ConversationOutcome.AttachmentNotFound;
        }

        foreach (Attachment row in rows)
        {
            row.MessageId = messageId;
            row.AttachedAt = scope.Change.Now;
        }

        return ConversationOutcome.Done;
    }

    /// <summary>The files of a message that it still shows: ready and lost ones.</summary>
    internal static Task<List<Guid>> OfMessageAsync(ConversationScope scope, Guid messageId) =>
        scope.Database.Attachments
            .Where(file => file.MessageId == messageId && (file.State == AttachmentState.Ready || file.State == AttachmentState.Lost))
            .Select(file => file.Id).ToListAsync(CancellationToken.None);

    /// <summary>In the change that edits a message, before anything else changes: the message gets exactly
    /// <paramref name="files"/>. New ones follow the rules of <see cref="AttachAsync"/>; those left out go, as with a deleted
    /// message.</summary>
    /// <param name="scope">Of the author.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="current">Its files now, from <see cref="OfMessageAsync"/>.</param>
    /// <param name="files">Its files afterwards.</param>
    /// <returns>The outcome, and whether its files changed.</returns>
    internal async Task<(ConversationOutcome Outcome, bool Changed)> ReplaceAsync(
        MemberScope scope, Guid messageId, IReadOnlyCollection<Guid> current, IReadOnlyCollection<Guid> files)
    {
        if (files.Count > Settings.MaxPerMessage)
        {
            return (ConversationOutcome.TooManyAttachments, false);
        }

        Guid[] added = [.. files.Except(current)];
        Guid[] removed = [.. current.Except(files)];
        ConversationOutcome attached = await AttachAsync(scope, messageId, added).ConfigureAwait(false);
        if (attached != ConversationOutcome.Done)
        {
            return (attached, false);
        }

        if (removed.Length > 0)
        {
            await scope.Database.Attachments.Where(file => removed.Contains(file.Id) && file.MessageId == messageId)
                .ExecuteUpdateAsync(set => set.SetProperty(file => file.State, AttachmentState.Deleting).SetProperty(file => file.StateSince, scope.Change.Now),
                    CancellationToken.None).ConfigureAwait(false);
        }

        return (ConversationOutcome.Done, added.Length + removed.Length > 0);
    }

    /// <summary>In the change that deletes a message: its files go with it.</summary>
    internal static Task DetachAllAsync(ConversationScope scope, Guid messageId) =>
        scope.Database.Attachments
            .Where(file => file.MessageId == messageId && (file.State == AttachmentState.Ready || file.State == AttachmentState.Lost))
            .ExecuteUpdateAsync(set => set.SetProperty(file => file.State, AttachmentState.Deleting).SetProperty(file => file.StateSince, scope.Change.Now),
                CancellationToken.None);

    /// <summary>The file if the user sees it: an own one not sent yet, or one of a message that is not deleted and, with its
    /// thread, not cleared away for the user.</summary>
    private static async Task<(bool Member, Attachment? File)> FindVisibleAsync(
        NexusDbContext database, Guid me, Guid id, Guid fileId, CancellationToken cancellationToken)
    {
        long? after = await database.ConversationMembers.Where(member => member.ConversationId == id && member.UserId == me)
            .Select(member => (long?)member.VisibleAfter).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (after is not { } visibleAfter)
        {
            return (false, null);
        }

        IQueryable<Message> visible = database.Messages.Where(message => message.ConversationId == id && message.Sequence > visibleAfter);
        Attachment? file = await database.Attachments
            .Where(file => file.Id == fileId && file.ConversationId == id)
            .Where(file => (file.AttachedAt == null && file.UploaderId == me)
                || visible.Any(message => message.Id == file.MessageId && message.DeletedAt == null
                    && (message.ThreadId == null || visible.Any(root => root.Id == message.ThreadId))))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return (true, file);
    }

    /// <summary>Two levels of folders from the random end of the ID, so that no folder grows large.</summary>
    private static string KeyOf(Guid id)
    {
        string hex = id.ToString("N");
        return $"{hex[30..32]}/{hex[28..30]}/{hex}";
    }

    private async Task<(ConversationOutcome, AttachmentView?, string?)> StoreAsync(
        Attachment row, UploadFacts facts, Stream content, CancellationToken cancellationToken)
    {
        TransformedUpload transformed = await transform.ApplyAsync(content, facts, cancellationToken).ConfigureAwait(false);
        MeasuredStream measured = new(transformed.Content, Settings.MaxFileBytes);
        await using (measured.ConfigureAwait(false))
        {
            try
            {
                await store.Files.WriteAsync(row.StorageKey, measured, cancellationToken).ConfigureAwait(false);
            }
            catch (TooLargeException)
            {
                await GiveUpAsync(row).ConfigureAwait(false);
                return (ConversationOutcome.FileTooLarge, null, null);
            }
            catch
            {
                await GiveUpAsync(row).ConfigureAwait(false);
                throw;
            }

            FileFacts found = AttachmentContent.Inspect(measured.Head, facts.DeclaredType);
            if ((await policy.AfterAsync(new StoredFacts(facts, found.ContentType, measured.Count), cancellationToken).ConfigureAwait(false))
                .Refusal is { } after)
            {
                await GiveUpAsync(row).ConfigureAwait(false);
                return (ConversationOutcome.AttachmentRefused, null, after);
            }

            bool ready = await changes.RunAsync([], async change =>
                await change.Database.Attachments
                    .Where(file => file.Id == row.Id && file.State == AttachmentState.Uploading && file.ConversationId != null)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(file => file.State, AttachmentState.Ready)
                        .SetProperty(file => file.StateSince, change.Now)
                        .SetProperty(file => file.VerifiedAt, change.Now)
                        .SetProperty(file => file.Size, measured.Count)
                        .SetProperty(file => file.Sha256, measured.Sha256)
                        .SetProperty(file => file.ContentType, found.ContentType)
                        .SetProperty(file => file.Width, found.Width)
                        .SetProperty(file => file.Height, found.Height), CancellationToken.None).ConfigureAwait(false) == 1,
                CancellationToken.None).ConfigureAwait(false);
            if (!ready)
            {
                // The conversation went meanwhile; housekeeping removes the row and the bytes.
                return (ConversationOutcome.NotFound, null, null);
            }

            Metrics.AttachmentsStored.Add(1);
            Metrics.AttachmentBytesStored.Add(measured.Count);
            return (ConversationOutcome.Done, new AttachmentView(
                row.Id, row.Name, found.ContentType, measured.Count, found.Width, found.Height, true, transformed.LocationRemoved), null);
        }
    }

    /// <summary>After a failed upload: the bytes and the row go now. If that fails too, housekeeping does it later.</summary>
    private async Task GiveUpAsync(Attachment row)
    {
#pragma warning disable CA1031 // Cleaning up must not hide why the upload failed.
        try
        {
            await store.Files.DeleteAsync(row.StorageKey, CancellationToken.None).ConfigureAwait(false);
            await changes.RunAsync([], change => change.Database.Attachments.Where(file => file.Id == row.Id && file.State == AttachmentState.Uploading)
                .ExecuteDeleteAsync(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            NotCleanedUp(logger, row.Id, exception);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(EventId = 2033, Level = LogLevel.Warning, Message = "A failed upload of {Id} is left to housekeeping")]
    private static partial void NotCleanedUp(ILogger logger, Guid id, Exception exception);
}
