using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Meety.Nexus.Server.Mail;

/// <summary>One mail: text, perhaps with a calendar file.</summary>
/// <param name="To">One address.</param>
/// <param name="Subject">One line.</param>
/// <param name="Text">It can contain a code, so it is in no log.</param>
/// <param name="ExpiresAt">Afterwards it is of no use, so it is not sent any more.</param>
/// <param name="Calendar">A calendar file (<c>text/calendar</c>) as an attachment.</param>
/// <param name="Picture">A PNG picture as an attachment.</param>
public sealed record MailMessage(string To, string Subject, string Text, DateTimeOffset ExpiresAt, string? Calendar = null, MailPicture? Picture = null);

/// <summary>A picture that a mail carries.</summary>
/// <param name="FileName">As the recipient sees it.</param>
/// <param name="Png">The content.</param>
public sealed record MailPicture(string FileName, ReadOnlyMemory<byte> Png);

/// <summary>Why a mail was not delivered, in words that contain nothing of it.</summary>
public enum MailFailure
{
    /// <summary>No connection, or no answer in time.</summary>
    NotReachable,

    /// <summary>The certificate does not fit, or the server cannot encrypt.</summary>
    NotEncrypted,

    /// <summary>User name or password.</summary>
    SignInRefused,

    /// <summary>The server does not take this mail: the recipient, the sender or the content.</summary>
    Refused,

    /// <summary>The server asks to come back later, or does something unexpected.</summary>
    TemporaryProblem,
}

/// <summary>Gives mails to the mail server of the operator.</summary>
public sealed class SmtpDelivery(IOptions<MailOptions> options)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <returns><c>null</c> if the server has taken it.</returns>
    public async Task<MailFailure?> DeliverAsync(MailMessage mail, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(mail);
        MailOptions settings = options.Value;
        using MimeMessage message = new();
        message.From.Add(MailboxAddress.Parse(settings.From));
        message.To.Add(new MailboxAddress(null, mail.To));
        message.Subject = mail.Subject;
        message.Headers.Add("Auto-Submitted", "auto-generated"); // No answers from absent people.
        TextPart text = new("plain") { Text = mail.Text };
        Multipart parts = new("mixed") { text };
        if (mail.Calendar is { } calendar)
        {
            TextPart file = new("calendar") { Text = calendar, FileName = "meeting.ics" };
            file.ContentType.Parameters.Add("method", "PUBLISH");
            file.ContentDisposition = new ContentDisposition(ContentDisposition.Attachment) { FileName = "meeting.ics" };
            parts.Add(file);
        }

        if (mail.Picture is { } picture)
        {
            parts.Add(new MimePart("image", "png")
            {
                Content = new MimeContent(new MemoryStream(picture.Png.ToArray())),
                ContentDisposition = new ContentDisposition(ContentDisposition.Attachment) { FileName = picture.FileName },
                ContentTransferEncoding = ContentEncoding.Base64,
            });
        }

        message.Body = parts.Count > 1 ? parts : text;

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(Patience);
        using SmtpClient client = new()
        {
            CheckCertificateRevocation = false, // Many networks of servers cannot reach the lists. The certificate itself is checked.
        };
        try
        {
            await client.ConnectAsync(settings.Host, settings.PortOrUsual, settings.Security switch
            {
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.StartTls => SecureSocketOptions.StartTls, // Fails if the server does not offer it.
                _ => SecureSocketOptions.None,
            }, limit.Token).ConfigureAwait(false);
            if (settings.UserName.Length > 0)
            {
                await client.AuthenticateAsync(settings.UserName, settings.Password, limit.Token).ConfigureAwait(false);
            }

            await client.SendAsync(message, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return MailFailure.NotReachable;
        }
        catch (Exception exception) when (exception is not OperationCanceledException && Failure(exception) is { } failure)
        {
            return failure;
        }

#pragma warning disable CA1031 // The mail is delivered. How the connection ends does not matter.
        try
        {
            await client.DisconnectAsync(quit: true, limit.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Closed by the other side.
        }
#pragma warning restore CA1031

        return null;
    }

    private static MailFailure? Failure(Exception exception) => exception switch
    {
        SslHandshakeException => MailFailure.NotEncrypted,
        AuthenticationException => MailFailure.SignInRefused,
        SmtpCommandException { StatusCode: >= (SmtpStatusCode)500 } => MailFailure.Refused,
        NotSupportedException => MailFailure.NotEncrypted, // No STARTTLS.
        SocketException or IOException or ServiceNotConnectedException => MailFailure.NotReachable,
        CommandException or ProtocolException or ServiceNotAuthenticatedException => MailFailure.TemporaryProblem,
        _ => null,
    };
}
