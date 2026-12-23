using System.Linq.Expressions;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Meety.Nexus.Server.Administration;

/// <summary>A user as an operator sees them.</summary>
/// <param name="Id">Never changes.</param>
/// <param name="LoginName">Unique.</param>
/// <param name="DisplayName">What others see.</param>
/// <param name="Disabled">Cannot sign in and cannot be found.</param>
/// <param name="CreatedAt">When the account was made.</param>
/// <param name="Devices">How many are signed in.</param>
/// <param name="Connected">How many of them listen now.</param>
/// <param name="CodeExpiresAt">Of the unused one-time code; <c>null</c> if there is none.</param>
/// <param name="Email">The e-mail address; <c>null</c> if there is none. Other users do not see it.</param>
/// <param name="Picture">The version of the picture; <c>null</c> if there is none.</param>
public sealed record UserInfo(
    Guid Id, string LoginName, string DisplayName, bool Disabled, DateTimeOffset CreatedAt, int Devices, int Connected, DateTimeOffset? CodeExpiresAt,
    string? Email, string? Picture);

/// <summary>Only what is named changes.</summary>
/// <param name="LoginName">Follows <see cref="Names.LoginKey"/>.</param>
/// <param name="DisplayName">Result of <see cref="Names.Clean"/>.</param>
/// <param name="Disabled">Disabling signs out all devices. Enabling brings none of them back.</param>
/// <param name="Email">Result of <see cref="EmailAddresses.Clean"/>, or empty to remove it. Counts as confirmed. Whoever has the mailbox can
/// perhaps sign in as this user, so an administrator has to have entered the password recently.</param>
public sealed record UserChange(string? LoginName, string? DisplayName, bool? Disabled, string? Email = null);

public enum AdministrationOutcome
{
    Done,
    UnknownUser,
    UnknownDevice,
    LoginNameTaken,
    EmailTaken,
    UserDisabled,
}

/// <summary>What operators do with users, their codes and their devices. Every change has the same effects as
/// one by the user: calls end, streams close, others are told.</summary>
public sealed class UserAdministration(
    Changes changes, CallService calls, EmailService emails, IDbContextFactory<NexusDbContext> contexts, Subscriptions streams, TimeProvider time)
{
    public const int PageSize = 50;

    /// <param name="text">Part of a name, or <c>null</c> for everybody.</param>
    /// <param name="after">Only users whose login name comes after this one.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>By login name, and whether there are more.</returns>
    public async Task<(IReadOnlyList<UserInfo> Users, bool More)> ListAsync(string? text, string? after, CancellationToken cancellationToken)
    {
        string? pattern = string.IsNullOrWhiteSpace(text) ? null : SearchText.Pattern(text.Trim());
        string? last = after?.ToLowerInvariant();
        List<UserInfo> found = await ReadAsync(
            user => (pattern == null || EF.Functions.ILike(user.DisplayName, pattern, "\\") || EF.Functions.ILike(user.LoginKey, pattern, "\\"))
                && (last == null || string.Compare(user.LoginKey, last) > 0),
            PageSize + 1, cancellationToken).ConfigureAwait(false);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    public async Task<UserInfo?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        (await ReadAsync(user => user.Id == id, 1, cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    /// <param name="loginName">Complete, in any case.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public async Task<UserInfo?> FindAsync(string loginName, CancellationToken cancellationToken)
    {
        string? key = Names.LoginKey(loginName);
        return (await ReadAsync(user => user.LoginKey == key, 1, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
    }

    /// <param name="actor">Who does it.</param>
    /// <param name="loginName">Follows <see cref="Names.LoginKey"/>.</param>
    /// <param name="displayName">Result of <see cref="Names.Clean"/>.</param>
    /// <param name="email">Result of <see cref="EmailAddresses.Clean"/>, or <c>null</c>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    public async Task<(AdministrationOutcome Outcome, UserInfo? User)> CreateAsync(
        Actor actor, string loginName, string displayName, string? email, CancellationToken cancellationToken)
    {
        string key = Names.LoginKey(loginName) ?? throw new ArgumentException("Not a login name.", nameof(loginName));
        Guid id = Guid.NewGuid();
        (AdministrationOutcome outcome, DateTimeOffset now) = await UnlessTakenAsync(() => changes.RunAsync([], async change =>
        {
            change.Database.Users.Add(new User
            {
                Id = id,
                LoginName = loginName,
                LoginKey = key,
                DisplayName = displayName,
                CreatedAt = change.Now,
                Email = email,
                EmailKey = email is null ? null : EmailAddresses.Key(email),
                RemovesPhotoLocation = await change.Database.NewUsersRemovePhotoLocationAsync().ConfigureAwait(false),
            });
            await change.RecordAsync(actor, AuditAction.CreateUser, id).ConfigureAwait(false);
            return (AdministrationOutcome.Done, change.Now);
        }, cancellationToken), taken => (taken, default)).ConfigureAwait(false);
        return (outcome, outcome is AdministrationOutcome.Done ? new UserInfo(id, loginName, displayName, false, now, 0, 0, null, email, null) : null);
    }

    public async Task<AdministrationOutcome> ChangeAsync(Actor actor, Guid id, UserChange wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        string? key = wanted.LoginName is null ? null : Names.LoginKey(wanted.LoginName) ?? throw new ArgumentException("Not a login name.", nameof(wanted));
        string? emailBefore = null;
        AdministrationOutcome outcome = await UnlessTakenAsync(
            () => wanted.Disabled is true ? calls.EndingCallOfAsync(id, ApplyAsync, cancellationToken) : changes.RunAsync([id], ApplyAsync, cancellationToken),
            taken => taken).ConfigureAwait(false);
        if (outcome is AdministrationOutcome.Done)
        {
            emails.TellBefore(emailBefore);
        }

        return outcome;

        async Task<AdministrationOutcome> ApplyAsync(Change change)
        {
            if (await change.Database.Users.SingleOrDefaultAsync(row => row.Id == id, CancellationToken.None).ConfigureAwait(false) is not { } user)
            {
                return AdministrationOutcome.UnknownUser;
            }

            // Their clients show the names, and whether the user can be called.
            bool seen = (wanted.DisplayName is { } name && name != user.DisplayName)
                || (wanted.LoginName is not null && wanted.LoginName != user.LoginName)
                || (wanted.Disabled is { } disabling && disabling != user.Disabled);
            Guid[] others = seen ? await change.WhoSeesAsync(id).ConfigureAwait(false) : [];
            (user.LoginName, user.LoginKey) = (wanted.LoginName ?? user.LoginName, key ?? user.LoginKey);
            user.DisplayName = wanted.DisplayName ?? user.DisplayName;
            user.Disabled = wanted.Disabled ?? user.Disabled;
            await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            if (wanted.Disabled is true)
            {
                await change.SignOutAsync(id, null).ConfigureAwait(false);
            }

            await change.RaiseRevisionsAsync([id, .. others]).ConfigureAwait(false);
            if (wanted.Email is { } email)
            {
                emailBefore = await change.SetEmailAsync(id, email.Length == 0 ? null : email).ConfigureAwait(false);
                await change.RecordAsync(actor, AuditAction.ChangeEmail, id, dangerous: true).ConfigureAwait(false);
            }

            if (wanted.LoginName is not null || wanted.DisplayName is not null)
            {
                await change.RecordAsync(actor, AuditAction.ChangeUser, id).ConfigureAwait(false);
            }

            if (wanted.Disabled is { } disabled)
            {
                await change.RecordAsync(actor, disabled ? AuditAction.DisableUser : AuditAction.EnableUser, id).ConfigureAwait(false);
            }

            return AdministrationOutcome.Done;
        }
    }

    /// <summary>Removes everything personal of the user: name, login, e-mail, picture, devices, codes, settings, directory
    /// entries, uploads not sent. The row stays as a deleted account with its ID, which nobody finds or reaches, so that the
    /// messages and reactions of the user keep pointing at somebody; see <see cref="DeletedAccounts.LeaveAllAsync"/>. The calls of
    /// others stay in their history without the other person.</summary>
    public async Task<AdministrationOutcome> DeleteAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        return await calls.EndingCallOfAsync(id, async change =>
        {
            NexusDbContext database = change.Database;
            Guid[] others = await change.WhoSeesAsync(id).ConfigureAwait(false);
            await change.SignOutAsync(id, null).ConfigureAwait(false);
            await database.StartRequests.Where(request => request.RecipientId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            if (!await ExistsAsync(change, id).ConfigureAwait(false))
            {
                return AdministrationOutcome.UnknownUser;
            }

            await DeletedAccounts.LeaveAllAsync(change, id).ConfigureAwait(false);
            await change.RemovePictureAsync(id).ConfigureAwait(false);
            await database.EmailCodes.Where(code => code.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await database.UserSettings.Where(setting => setting.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await database.Directory.Where(entry => entry.OwnerId == id || entry.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await database.ActiveCalls.Where(active => active.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            await database.Invitations.Where(invitation => invitation.UserId == id)
                .ExecuteUpdateAsync(set => set.SetProperty(invitation => invitation.UserId, (Guid?)null), CancellationToken.None).ConfigureAwait(false);
            await database.Attachments
                .Where(file => file.UploaderId == id && file.AttachedAt == null
                    && (file.State == AttachmentState.Uploading || file.State == AttachmentState.Ready))
                .ExecuteUpdateAsync(set => set.SetProperty(file => file.State, AttachmentState.Deleting).SetProperty(file => file.StateSince, change.Now),
                    CancellationToken.None).ConfigureAwait(false);
            string key = $"removed:{id:N}";
            await database.Users.Where(user => user.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(user => user.LoginName, string.Empty).SetProperty(user => user.LoginKey, key)
                .SetProperty(user => user.DisplayName, User.RemovedName)
                .SetProperty(user => user.Email, (string?)null).SetProperty(user => user.EmailKey, (string?)null)
                .SetProperty(user => user.Picture, (string?)null).SetProperty(user => user.Disabled, true)
                .SetProperty(user => user.ShowsPresence, false).SetProperty(user => user.RemovedAt, change.Now), CancellationToken.None)
                .ConfigureAwait(false);

            await change.RaiseRevisionsAsync(others).ConfigureAwait(false);
            await change.RecordAsync(actor, AuditAction.DeleteUser, id, dangerous: true).ConfigureAwait(false);
            return AdministrationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes a new code. An earlier one that was not used stops working. Whoever has a code becomes this
    /// user, so an administrator has to have entered the password recently.</summary>
    public async Task<(AdministrationOutcome Outcome, NewCode? Code)> CreateCodeAsync(Actor actor, Guid id, TimeSpan validity, CancellationToken cancellationToken)
    {
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        return await changes.RunAsync<(AdministrationOutcome, NewCode?)>([id], async change =>
        {
            bool? disabled = await change.Database.Users.Where(user => user.Id == id).Select(user => (bool?)user.Disabled)
                .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (disabled is not false)
            {
                return (disabled is null ? AdministrationOutcome.UnknownUser : AdministrationOutcome.UserDisabled, null);
            }

            await change.RecordAsync(actor, AuditAction.CreateCode, id, dangerous: true).ConfigureAwait(false);
            return (AdministrationOutcome.Done, await change.ReplaceCodeAsync(id, code, hash, validity).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Repeating it changes nothing.</summary>
    public Task<AdministrationOutcome> WithdrawCodeAsync(Actor actor, Guid id, CancellationToken cancellationToken) => changes.RunAsync([id], async change =>
    {
        if (!await ExistsAsync(change, id).ConfigureAwait(false))
        {
            return AdministrationOutcome.UnknownUser;
        }

        await change.Database.Codes.Where(code => code.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        await change.RecordAsync(actor, AuditAction.WithdrawCode, id).ConfigureAwait(false);
        return AdministrationOutcome.Done;
    }, cancellationToken);

    /// <summary>Signs out one device, or all.</summary>
    /// <param name="actor">Who does it.</param>
    /// <param name="id">Whose.</param>
    /// <param name="device"><c>null</c> for all.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns>And how many there were.</returns>
    public Task<(AdministrationOutcome Outcome, int Removed)> RemoveDevicesAsync(Actor actor, Guid id, Guid? device, CancellationToken cancellationToken) =>
        changes.RunAsync([id], async change =>
        {
            if (!await ExistsAsync(change, id).ConfigureAwait(false))
            {
                return (AdministrationOutcome.UnknownUser, 0);
            }

            int removed = await change.SignOutAsync(id, device).ConfigureAwait(false);
            if (removed == 0 && device is not null)
            {
                return (AdministrationOutcome.UnknownDevice, 0);
            }

            await change.RecordAsync(
                actor, device is null ? AuditAction.RemoveAllDevices : AuditAction.RemoveDevice, id, device, device is null ? removed : null).ConfigureAwait(false);
            return (AdministrationOutcome.Done, removed);
        }, cancellationToken);

    /// <summary>Repeating it changes nothing.</summary>
    public Task<AdministrationOutcome> RemovePictureAsync(Actor actor, Guid id, CancellationToken cancellationToken) => changes.RunAsync([id], async change =>
    {
        if (!await ExistsAsync(change, id).ConfigureAwait(false))
        {
            return AdministrationOutcome.UnknownUser;
        }

        if (await change.RemovePictureAsync(id).ConfigureAwait(false))
        {
            await change.RecordAsync(actor, AuditAction.RemovePicture, id).ConfigureAwait(false);
        }

        return AdministrationOutcome.Done;
    }, cancellationToken);

    private static Task<bool> ExistsAsync(Change change, Guid id) =>
        change.Database.Users.AnyAsync(user => user.Id == id, CancellationToken.None);

    private static async Task<T> UnlessTakenAsync<T>(Func<Task<T>> change, Func<AdministrationOutcome, T> taken)
    {
        try
        {
            return await change().ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return taken(EmailService.IsTaken(exception) ? AdministrationOutcome.EmailTaken : AdministrationOutcome.LoginNameTaken);
        }
    }

    private async Task<List<UserInfo>> ReadAsync(Expression<Func<User, bool>> wanted, int limit, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        Guid[] connected = [.. streams.Devices];
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users.Where(wanted).OrderBy(user => user.LoginKey).Take(limit)
                .Select(user => new UserInfo(
                    user.Id, user.LoginName, user.DisplayName, user.Disabled, user.CreatedAt,
                    database.Devices.Count(device => device.UserId == user.Id),
                    database.Devices.Count(device => device.UserId == user.Id && connected.Contains(device.Id)),
                    database.Codes.Where(code => code.UserId == user.Id && code.ExpiresAt > now).Select(code => (DateTimeOffset?)code.ExpiresAt).SingleOrDefault(),
                    user.Email, user.Picture))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
