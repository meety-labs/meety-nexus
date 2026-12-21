using System.Globalization;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Meetings;

namespace Meety.Nexus.Server.Accounts;

/// <summary>The texts of all mails. They contain no text that a user has written, so nobody can write to others
/// through them: an invitation names the user only as the operator has named them.</summary>
public sealed class EmailMessages(PublicAddress address, TimeProvider time)
{
    /// <summary>The link of a meeting, for the inviter or for others.</summary>
    /// <param name="to">One address.</param>
    /// <param name="inviter">The name of the user as the operator has set it.</param>
    /// <param name="link">Of the meeting.</param>
    /// <param name="startsAt">With the offset of the inviter, in which the times are shown. <c>null</c>: now.</param>
    /// <param name="endsAt">With <paramref name="startsAt"/>.</param>
    public MailMessage Invitation(string to, string inviter, string link, DateTimeOffset? startsAt, DateTimeOffset? endsAt)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (startsAt is not { } start || endsAt is not { } end)
        {
            return new(to, $"{inviter} invites you to a meeting", $"""
                {inviter} invites you to a meeting that has begun:

                {link}

                Sent by Meety Nexus at {address.Origin}.
                """, now.AddHours(1));
        }

        end = end.ToOffset(start.Offset);
        string when = $"{start.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)} to "
            + (end.Date == start.Date ? end.ToString("HH:mm", CultureInfo.InvariantCulture) : end.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture))
            + $" (UTC{(start.Offset < TimeSpan.Zero ? "-" : "+")}{start.Offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture)})";
        return new(to, $"{inviter} invites you to a meeting", $"""
            {inviter} invites you to a meeting:

            {when}

            {link}

            The link opens 15 minutes before the start. The attached file adds the meeting to a calendar.
            Sent by Meety Nexus at {address.Origin}.
            """, end, MeetingCalendar.Meeting($"Meeting with {inviter}", link, start, end, new Uri(address.Origin).Host, now));
    }

    /// <summary>An invitation to make an account. The QR code holds the link, for a phone.</summary>
    /// <param name="to">One address.</param>
    /// <param name="link">With the code.</param>
    /// <param name="code">For typing.</param>
    /// <param name="expiresAt">Of the invitation.</param>
    public MailMessage Welcome(string to, string link, string code, DateTimeOffset expiresAt) => new(to, "You are invited to Meety Nexus", $"""
        You are invited to make an account on Meety Nexus at {address.Origin}.

        Open this link on the device that you want to use:
        {link}

        Or scan the attached QR code with your phone, or enter this code under "Create an account":
        {code}

        The invitation works once, until {expiresAt.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)} UTC. Give it to nobody.
        If you did not expect it, ignore this mail.
        """, expiresAt, Picture: new MailPicture("invitation.png", QrCodes.Png(link)));

    public MailMessage Confirm(string to, string code, int minutes, DateTimeOffset expiresAt) => new(to, "Confirm your e-mail address", $"""
        Your code for Meety Nexus at {address.Origin}:

        {code}

        Enter it in the settings within {minutes} minutes. If you did not ask for it, ignore this mail.
        """, expiresAt);

    public MailMessage SignIn(string to, string code, int minutes, DateTimeOffset expiresAt) => new(to, "Your code to sign in", $"""
        Your code to sign in to Meety Nexus at {address.Origin}:

        {code}

        Or open this link on the device that you want to sign in:
        {address.SignInLink(code)}

        It works once, within {minutes} minutes. Give it to nobody. If you did not ask for it, ignore this mail.
        """, expiresAt);

    public MailMessage Changed(string to, DateTimeOffset expiresAt) => new(to, "Your e-mail address was changed", $"""
        This address no longer belongs to your account of Meety Nexus at {address.Origin}.

        If that was not you, tell the operator.
        """, expiresAt);

    public MailMessage Test(string to, DateTimeOffset expiresAt) => new(to, "Test of Meety Nexus", $"""
        Meety Nexus at {address.Origin} can send mail.
        """, expiresAt);
}
