using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

public enum NotificationOutcome
{
    /// <summary>Taken, or ignored because it says nothing that Nexus needs.</summary>
    Taken,

    /// <summary>Nexus takes no notifications.</summary>
    Off,

    /// <summary>The signature is missing, wrong or too old.</summary>
    Refused,

    /// <summary>This server does not own the database now; Meety tries again.</summary>
    NotNow,
}

/// <summary>Meety's notifications about the meetings of calls. They are hints: a meeting's end for the call's own
/// occurrence ends the call at once, a connection that came or went leads to a reading of the meeting. Everything else
/// waits for the reconciliation.</summary>
public sealed partial class MeetyNotifications(
    IOptions<MeetyOptions> options, CallService calls, MeetingReadings readings, DatabaseOwner owner, TimeProvider time, ILogger<MeetyNotifications> logger)
{
    public const string SignatureHeader = "Meety-Signature";

    private const int MaxRemembered = 10_000;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RefusalsLogged = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private long _lastRefusalLogged;

    public bool IsOn => options.Value.TakesNotifications;

    public async Task<NotificationOutcome> ReceiveAsync(string? signature, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!IsOn)
        {
            return NotificationOutcome.Off;
        }

        DateTimeOffset now = time.GetUtcNow();
        if (!IsSigned(signature, body, now))
        {
            LogRefusal(now);
            return NotificationOutcome.Refused;
        }

        if (owner.Current is not { } ownership)
        {
            return NotificationOutcome.NotNow;
        }

        if (Read(body) is not { } notification || MeetingOfCall(notification.Meeting) is not { } call || !IsNew(notification.Id, now))
        {
            return NotificationOutcome.Taken;
        }

        switch (notification.Type)
        {
            case "meeting.ended":
                await calls.MeetingEndedAsync(ownership, call, notification.Occurrence, cancellationToken).ConfigureAwait(false);
                break;
            case "connection.joined" or "connection.left":
                readings.Ask(call);
                break;
        }

        return NotificationOutcome.Taken;
    }

    /// <summary>Only Nexus's own meetings: <c>call:</c> and the call's id, as <see cref="MeetingEnd.ReferenceOf"/> writes it.</summary>
    internal static Guid? MeetingOfCall(string meeting) =>
        meeting.StartsWith("call:", StringComparison.Ordinal) && Guid.TryParseExact(meeting.AsSpan(5), "N", out Guid call) ? call : null;

    /// <summary><c>t=&lt;seconds&gt;,k=&lt;key id&gt;,v1=&lt;hex&gt;</c>: HMAC-SHA256 over the time, a dot and the body, within five
    /// minutes of this clock.</summary>
    private bool IsSigned(string? signature, string body, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        string? seconds = null, keyId = null, mac = null;
        foreach (string part in signature.Split(','))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            (string name, string value) = equals > 0 ? (part[..equals].Trim(), part[(equals + 1)..].Trim()) : (string.Empty, string.Empty);
            switch (name)
            {
                case "t":
                    seconds = value;
                    break;
                case "k":
                    keyId = value;
                    break;
                case "v1":
                    mac = value;
                    break;
            }
        }

        if (!long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out long at) || keyId != options.Value.NotificationKeyId
            || mac is not { Length: 64 } || (now - DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(at, 0, 253_402_300_799))).Duration() > Window)
        {
            return false;
        }

        byte[] given;
        try
        {
            given = Convert.FromHexString(mac);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.Value.NotificationSecret), Encoding.UTF8.GetBytes($"{seconds}.{body}"));
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>The same notification may come twice; within the window it is recognised by its id.</summary>
    private bool IsNew(string id, DateTimeOffset now)
    {
        if (_seen.Count > MaxRemembered)
        {
            foreach ((string old, DateTimeOffset at) in _seen)
            {
                if (now - at > Window * 2)
                {
                    _seen.TryRemove(old, out _);
                }
            }
        }

        return _seen.TryAdd(id, now);
    }

    private static Notification? Read(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            return root.ValueKind is JsonValueKind.Object && Text(root, "id") is { } id && Text(root, "type") is { } type
                && Text(root, "meeting") is { } meeting && Text(root, "occurrence") is { } occurrence
                ? new Notification(id, type, meeting, occurrence)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private void LogRefusal(DateTimeOffset now)
    {
        long last = Interlocked.Read(ref _lastRefusalLogged);
        if (now.UtcTicks - last >= RefusalsLogged.Ticks && Interlocked.CompareExchange(ref _lastRefusalLogged, now.UtcTicks, last) == last)
        {
            Refused(logger, $"{MeetyOptions.SectionName}:{nameof(MeetyOptions.NotificationSecret)}");
        }
    }

    [LoggerMessage(EventId = 4400, Level = LogLevel.Warning,
        Message = "A notification about meetings was refused: its signature is missing, wrong or not of the last five minutes. Check {Setting} and the clocks")]
    private static partial void Refused(ILogger logger, string setting);

    private sealed record Notification(string Id, string Type, string Meeting, string Occurrence);
}

public static class MeetyNotificationEndpoints
{
    /// <summary>Meety's notifications come here, at the address for users; it is no part of the Client API.</summary>
    public const string Path = "/integration/meety/v1/notifications";

    private const int MaxBody = 64 * 1024;

    public static void MapMeetyNotifications(this IEndpointRouteBuilder app) =>
        app.MapPost(Path, ReceiveAsync).At(Entrance.Client).AllowAnonymous().ExcludeFromDescription(); // The signature is the proof.

    private static async Task<IResult> ReceiveAsync(HttpContext context, MeetyNotifications notifications)
    {
        if (!notifications.IsOn)
        {
            return TypedResults.NotFound();
        }

        if (context.Request.ContentLength > MaxBody)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using StreamReader reader = new(context.Request.Body, Encoding.UTF8);
        char[] buffer = new char[MaxBody + 1];
        int read = await reader.ReadBlockAsync(buffer, context.RequestAborted).ConfigureAwait(false);
        if (read > MaxBody)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        return await notifications.ReceiveAsync(context.Request.Headers[MeetyNotifications.SignatureHeader], new string(buffer, 0, read), context.RequestAborted)
            .ConfigureAwait(false) switch
        {
            NotificationOutcome.Taken => TypedResults.NoContent(),
            NotificationOutcome.Refused => TypedResults.Unauthorized(),
            NotificationOutcome.NotNow => TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable),
            _ => TypedResults.NotFound(),
        };
    }
}
