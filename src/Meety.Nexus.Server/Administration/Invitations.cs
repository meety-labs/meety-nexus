using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Administration;

public enum InvitationState
{
    /// <summary>Can be used.</summary>
    Open,

    /// <summary>An account was made with it.</summary>
    Used,

    /// <summary>Not used in time.</summary>
    Expired,

    /// <summary>An administrator, or a newer invitation to the same address, has ended it.</summary>
    Withdrawn,
}

/// <summary>An invitation as administrators see it. The code is not in it: only its hash is kept.</summary>
/// <param name="Id">Never changes.</param>
/// <param name="State">What has become of it.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">Afterwards it cannot be used.</param>
/// <param name="Email">Where it was sent; <c>null</c> if it was passed on otherwise. The new account gets this address.</param>
/// <param name="Note">Whom it is for, as the administrator wrote it. The invited person does not see it.</param>
/// <param name="UsedAt">When the account was made.</param>
/// <param name="UserId">The account; <c>null</c> if there is none (any more).</param>
/// <param name="LoginName">Of the account.</param>
/// <param name="WithdrawnAt">When it was withdrawn.</param>
public sealed record InvitationInfo(
    Guid Id, InvitationState State, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string? Email, string? Note,
    DateTimeOffset? UsedAt, Guid? UserId, string? LoginName, DateTimeOffset? WithdrawnAt);

/// <summary>A new invitation. The code is given out only here.</summary>
/// <param name="Invitation">As it is listed.</param>
/// <param name="Code">Used once, to make one account.</param>
public sealed record NewInvitation(InvitationInfo Invitation, string Code);

public enum InvitationOutcome
{
    Done,
    UnknownInvitation,
    AlreadyUsed,
    EmailTaken,
    MailOff,

    /// <summary>Too many mails wait for the mail server.</summary>
    MailBusy,
}

/// <summary>Invitations to make an account: created, sent, listed and withdrawn by administrators. Using one is in
/// <see cref="AccountService.RegisterAsync"/>.</summary>
public sealed partial class Invitations(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, Mailer mailer, EmailMessages messages, PublicAddress address, TimeProvider time,
    ILogger<Invitations> logger)
{
    /// <summary>The newest so many are listed. Housekeeping keeps the list short anyway.</summary>
    public const int ListLimit = 200;

    /// <summary>The shortest validity that can be chosen. Less is hardly enough to read a mail.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(15);

    /// <summary>The longest validity that can be chosen.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromDays(30);

    /// <summary>Used, withdrawn and expired invitations are listed this long, then deleted.</summary>
    public static readonly TimeSpan KeptAfterEnd = TimeSpan.FromDays(30);

    /// <summary>Administrators can send invitations by mail.</summary>
    public bool MailIsOn => mailer.IsOn;

    public async Task<IReadOnlyList<InvitationInfo>> ListAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            var rows = await database.Invitations.AsNoTracking().OrderByDescending(row => row.CreatedAt).Take(ListLimit)
                .Select(row => new { Invitation = row, LoginName = database.Users.Where(user => user.Id == row.UserId).Select(user => user.LoginName).FirstOrDefault() })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. rows.Select(row => Info(row.Invitation, row.LoginName, now))];
        }
    }

    /// <summary>Makes an invitation and, with an address, sends it there. An open invitation to the same address stops working.</summary>
    /// <param name="actor">Who does it.</param>
    /// <param name="expiresAt">Between <see cref="Shortest"/> and <see cref="Longest"/> from now; checked by the caller.</param>
    /// <param name="email">Result of <see cref="EmailAddresses.Clean"/>, or <c>null</c>.</param>
    /// <param name="note">Result of <see cref="Names.Clean"/>, or <c>null</c>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    public async Task<(InvitationOutcome Outcome, NewInvitation? Created)> CreateAsync(
        Actor actor, DateTimeOffset expiresAt, string? email, string? note, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (email is not null && !mailer.IsOn)
        {
            return (InvitationOutcome.MailOff, null);
        }

        // Before anything is saved: with a full queue there is no invitation that nobody gets.
        using MailPlace? place = email is null ? null : mailer.Hold();
        if (email is not null && place is null)
        {
            return (InvitationOutcome.MailBusy, null);
        }

        string? key = email is null ? null : EmailAddresses.Key(email);
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        Guid id = Guid.NewGuid();
        (InvitationOutcome outcome, Invitation? made) = await changes.RunAsync<(InvitationOutcome, Invitation?)>([], async change =>
        {
            if (key is not null && await change.Database.Users.AnyAsync(user => user.EmailKey == key, CancellationToken.None).ConfigureAwait(false))
            {
                return (InvitationOutcome.EmailTaken, null);
            }

            if (email is not null)
            {
                // Comparing the stored addresses in their compared form; there are few open invitations.
                List<Invitation> open = await change.Database.Invitations
                    .Where(row => row.Email != null && row.UsedAt == null && row.WithdrawnAt == null && row.ExpiresAt > change.Now)
                    .ToListAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (Invitation earlier in open.Where(row => EmailAddresses.Key(row.Email!) == key))
                {
                    earlier.WithdrawnAt = change.Now;
                }
            }

            Invitation invitation = new()
            {
                Id = id,
                CodeHash = hash,
                Email = email,
                Note = note,
                AdministratorId = actor.AdministratorId,
                CreatedAt = change.Now,
                ExpiresAt = expiresAt,
            };
            change.Database.Invitations.Add(invitation);
            await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await change.RecordAsync(actor, AuditAction.CreateInvitation, subject: id, dangerous: true).ConfigureAwait(false);
            return (InvitationOutcome.Done, invitation);
        }, cancellationToken).ConfigureAwait(false);

        if (made is null)
        {
            return (outcome, null);
        }

        Created(logger, id, email is not null);
        place?.Send(messages.Welcome(email!, address.InvitationLink(code), code, made.ExpiresAt));
        return (InvitationOutcome.Done, new NewInvitation(Info(made, null, made.CreatedAt), code));
    }

    /// <summary>The invitation cannot be used any more. Repeating it, or withdrawing one that has expired, changes nothing.</summary>
    public Task<InvitationOutcome> WithdrawAsync(Actor actor, Guid id, CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        Invitation? invitation = await change.Database.Invitations.FromSql($"SELECT * FROM invitations WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
        if (invitation is null)
        {
            return InvitationOutcome.UnknownInvitation;
        }

        if (invitation.UsedAt is not null)
        {
            return InvitationOutcome.AlreadyUsed;
        }

        if (invitation.WithdrawnAt is null && invitation.ExpiresAt > change.Now)
        {
            invitation.WithdrawnAt = change.Now;
            await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await change.RecordAsync(actor, AuditAction.WithdrawInvitation, subject: id).ConfigureAwait(false);
        }

        return InvitationOutcome.Done;
    }, cancellationToken);

    /// <summary>For recovery: open invitations stop working.</summary>
    /// <param name="change">Any.</param>
    /// <param name="createdBefore">Only those made before; <c>null</c> for all.</param>
    /// <returns>How many.</returns>
    internal static Task<int> WithdrawOpenAsync(Change change, DateTimeOffset? createdBefore) => change.Database.Invitations
        .Where(row => row.UsedAt == null && row.WithdrawnAt == null && row.ExpiresAt > change.Now && (createdBefore == null || row.CreatedAt < createdBefore))
        .ExecuteUpdateAsync(set => set.SetProperty(row => row.WithdrawnAt, change.Now), CancellationToken.None);

    /// <summary>For housekeeping.</summary>
    internal static Task<int> DeleteOldAsync(Change change)
    {
        DateTimeOffset old = change.Now - KeptAfterEnd;
        return change.Database.Invitations
            .Where(row => (row.UsedAt ?? row.WithdrawnAt ?? row.ExpiresAt) < old)
            .ExecuteDeleteAsync(CancellationToken.None);
    }

    private static InvitationInfo Info(Invitation row, string? loginName, DateTimeOffset now) => new(
        row.Id,
        row.UsedAt is not null ? InvitationState.Used
            : row.WithdrawnAt is not null ? InvitationState.Withdrawn
            : row.ExpiresAt <= now ? InvitationState.Expired
            : InvitationState.Open,
        row.CreatedAt, row.ExpiresAt, row.Email, row.Note, row.UsedAt, row.UserId, loginName, row.WithdrawnAt);

    [LoggerMessage(EventId = 2010, Level = LogLevel.Information, Message = "Invitation {InvitationId} was created (sent by mail: {ByMail})")]
    private static partial void Created(ILogger logger, Guid invitationId, bool byMail);
}
