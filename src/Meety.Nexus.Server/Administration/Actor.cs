using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Administration;

/// <summary>Who administers: a signed-in administrator, or the command line on the server.</summary>
public sealed record Actor
{
    public static readonly Actor CommandLine = new(null, null);

    private Actor(Guid? administratorId, Guid? sessionId) => (AdministratorId, SessionId) = (administratorId, sessionId);

    public Guid? AdministratorId { get; }

    public Guid? SessionId { get; }

    public static Actor Administrator(Guid id, Guid session) => new(id, session);
}

/// <summary>The password has to be entered again first.</summary>
public sealed class ConfirmationRequiredException() : Exception("The password was not entered recently.");

public static class ActingAdministrator
{
    /// <summary>Every change by an administrator checks the session again here, so it was either finished
    /// before the session ended, or it is refused. Saves the audit record with the change.</summary>
    /// <param name="change">With its users locked already: sessions come last in the order of locks.</param>
    /// <param name="actor">Whose session counts.</param>
    /// <param name="action">What is done.</param>
    /// <param name="user">Whom it is about.</param>
    /// <param name="subject">The device or administrator that it is about.</param>
    /// <param name="count">How many, if it is about many.</param>
    /// <param name="dangerous">Needs a password that was entered recently.</param>
    /// <exception cref="SignedOutException">Nothing is changed.</exception>
    /// <exception cref="ConfirmationRequiredException">Nothing is changed.</exception>
    public static async Task RecordAsync(
        this Change change, Actor actor, AuditAction action, Guid? user = null, Guid? subject = null, int? count = null, bool dangerous = false)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.SessionId is { } id)
        {
            // Whoever wants to end the session waits until this change is saved.
            AdminSession? session = await change.Database.AdminSessions
                .FromSql($"SELECT * FROM admin_sessions WHERE id = {id} FOR SHARE").AsNoTracking()
                .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (session is null || AdminSessions.EndOf(session) <= change.Now)
            {
                throw new SignedOutException();
            }

            if (dangerous && session.ConfirmedAt + AdminSessions.ConfirmedFor <= change.Now)
            {
                throw new ConfirmationRequiredException();
            }
        }

        Record(change, actor, action, user, subject, count);
    }

    /// <summary>The end of work that an administrator began, also after the session has ended: it was allowed when it
    /// began.</summary>
    public static void RecordEnd(this Change change, Actor actor, AuditAction action, int? count = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(actor);
        Record(change, actor, action, null, null, count);
    }

    private static void Record(Change change, Actor actor, AuditAction action, Guid? user, Guid? subject, int? count) =>
        change.Record(new AuditRecord
        {
            At = change.Now,
            Action = action,
            Succeeded = true,
            AdministratorId = actor.AdministratorId,
            Local = actor.SessionId is null,
            UserId = user,
            SubjectId = subject,
            Count = count,
        });
}
