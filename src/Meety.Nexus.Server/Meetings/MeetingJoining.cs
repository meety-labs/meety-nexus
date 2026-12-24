using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Meetings;

/// <summary>What a device gets to enter the meeting of its call: a link of its own, media credentials, or why there is none.</summary>
/// <param name="Result">Whether the device may enter now; otherwise why not.</param>
/// <param name="Admission">Only when it may: Meety's answer.</param>
/// <param name="Additional">The party is in the meeting from another device already: this one enters with camera, microphone
/// and sound off.</param>
public sealed record JoinOutcome(CallResult Result, AdmissionAnswer? Admission, bool Additional = false);

/// <summary>What Meety's page does when the person leaves, as the client that opens it asks.</summary>
public enum Departure
{
    /// <summary>Close the window: a window of the client's own.</summary>
    Close,

    /// <summary>Back to the web client: an installed web app.</summary>
    Return,

    /// <summary>Close the tab, or back to the web client if it cannot be closed: a tab of a browser.</summary>
    CloseOrReturn,
}

/// <summary>Asks Meety for an admission for a device of a party: each one a connection of its own, as the call's party.
/// Nexus keeps none of them.</summary>
public sealed class MeetingJoining(CallService calls, MeetyClient meety, PublicAddress address)
{
    /// <summary>Long enough for a browser to open Meety's page; it bounds only entering.</summary>
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(15);

    /// <summary>A personal link for another browser is shown, maybe as a QR code: as short as is still usable.</summary>
    public static readonly TimeSpan ElsewhereLifetime = TimeSpan.FromMinutes(5);

    /// <summary>A link for Meety's page on this device. The first connection of the party enters at once with the devices of
    /// the call's type; one more, from another device, with everything off.</summary>
    public Task<JoinOutcome> JoinAsync(SignedInDevice device, Guid call, Departure departure, CancellationToken cancellationToken) =>
        AdmitAsync(device, call, (entry, displayName, participant) => entry.Additional
            ? new AdmissionRequest(participant, displayName, Sound: false, JoinDirectly: true, ExpiresIn: LinkLifetime, OnLeave: Leave(departure), ReturnUrl: Back(departure))
            : new AdmissionRequest(
                participant, displayName, Camera: entry.Type is CallType.Video, Microphone: true, JoinDirectly: true, ExpiresIn: LinkLifetime,
                OnLeave: Leave(departure), ReturnUrl: Back(departure)),
            cancellationToken);

    /// <summary>A personal link for another browser, which needs no Nexus: the same party, a connection of its own, everything
    /// off, Meety's page first. Anyone with it can join as the user while it is valid.</summary>
    public Task<JoinOutcome> ElsewhereAsync(SignedInDevice device, Guid call, CancellationToken cancellationToken) =>
        AdmitAsync(device, call, (_, displayName, participant) => new AdmissionRequest(
            participant, displayName, Sound: false, ExpiresIn: ElsewhereLifetime, OnLeave: LeaveAction.Stay), cancellationToken);

    /// <summary>Media credentials for a client of one's own, under the same conditions as the link.</summary>
    public Task<JoinOutcome> CredentialsAsync(SignedInDevice device, Guid call, CancellationToken cancellationToken) =>
        AdmitAsync(device, call, (_, displayName, participant) => new AdmissionRequest(participant, displayName, Credentials: true), cancellationToken);

    private static LeaveAction Leave(Departure departure) => departure switch
    {
        Departure.Return => LeaveAction.Return,
        Departure.CloseOrReturn => LeaveAction.CloseOrReturn,
        _ => LeaveAction.Close,
    };

    /// <summary>Always the web client of this server: a client names no address of its own.</summary>
    private Uri? Back(Departure departure) => departure is Departure.Close ? null : new Uri(address.Origin + "/");

    private async Task<JoinOutcome> AdmitAsync(
        SignedInDevice device, Guid call, Func<MeetingEntry, string, string, AdmissionRequest> admission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        (CallResult result, MeetingEntry? entry) = await calls.MeetingEntryAsync(device, call, cancellationToken).ConfigureAwait(false);
        if (entry is not { } may)
        {
            return new JoinOutcome(result, null);
        }

        // Nobody is locked while Meety is asked. So the call can end or the device be signed out meanwhile.
        string participant = may.Role is CallRole.Caller ? "caller" : "recipient";
        AdmissionAnswer answer = await meety.AdmitAsync(
            MeetyClient.ReferenceOf(call), admission(may, device.User.DisplayName, participant), cancellationToken).ConfigureAwait(false);
        (result, entry) = await calls.MeetingEntryAsync(device, call, cancellationToken, answer.Failure is null ? answer.Participant : null).ConfigureAwait(false);
        return new JoinOutcome(result, entry is null ? null : answer, may.Additional);
    }
}
