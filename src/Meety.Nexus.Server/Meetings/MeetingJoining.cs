using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Meetings;

/// <summary>What a device gets to enter the meeting of its call: a link of its own, media credentials, or why there is none.</summary>
/// <param name="Result">Whether the device may enter now; otherwise why not.</param>
/// <param name="Admission">Only when it may: Meety's answer.</param>
public sealed record JoinOutcome(CallResult Result, AdmissionAnswer? Admission);

/// <summary>Asks Meety for an admission for a device that has the call: each one a connection of its own, as the
/// call's party. Nexus keeps none of them.</summary>
public sealed class MeetingJoining(CallService calls, MeetyClient meety)
{
    /// <summary>Long enough for a browser to open Meety's page; it bounds only entering.</summary>
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(15);

    /// <summary>A link for Meety's page: it enters at once with the devices of the call's type, and closes the page on leaving.</summary>
    public Task<JoinOutcome> JoinAsync(SignedInDevice device, Guid call, CancellationToken cancellationToken) =>
        AdmitAsync(device, call, (type, displayName, participant) => new AdmissionRequest(
            participant, displayName, Camera: type is CallType.Video, Microphone: true, JoinDirectly: true, ExpiresIn: LinkLifetime, OnLeave: LeaveAction.Close),
            cancellationToken);

    /// <summary>Media credentials for a client of one's own, under the same conditions as the link.</summary>
    public Task<JoinOutcome> CredentialsAsync(SignedInDevice device, Guid call, CancellationToken cancellationToken) =>
        AdmitAsync(device, call, (_, displayName, participant) => new AdmissionRequest(participant, displayName, Credentials: true), cancellationToken);

    private async Task<JoinOutcome> AdmitAsync(
        SignedInDevice device, Guid call, Func<CallType, string, string, AdmissionRequest> admission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        (CallResult result, (CallType Type, CallRole Role)? entry) = await calls.MeetingEntryAsync(device, call, cancellationToken).ConfigureAwait(false);
        if (entry is not { } may)
        {
            return new JoinOutcome(result, null);
        }

        // Nobody is locked while Meety is asked. So the call can end or the device be signed out meanwhile.
        string participant = may.Role is CallRole.Caller ? "caller" : "recipient";
        AdmissionAnswer answer = await meety.AdmitAsync(
            MeetyClient.ReferenceOf(call), admission(may.Type, device.User.DisplayName, participant), cancellationToken).ConfigureAwait(false);
        (result, entry) = await calls.MeetingEntryAsync(device, call, cancellationToken, answer.Failure is null ? answer.Participant : null).ConfigureAwait(false);
        return new JoinOutcome(result, entry is null ? null : answer);
    }
}
