using System.Diagnostics.CodeAnalysis;

namespace Meety.Nexus.Server.Storage;

public enum CallType
{
    Audio,
    Video,
}

public enum CallState
{
    /// <summary>No device of the recipient has reported yet that it rings.</summary>
    Connecting,

    /// <summary>The system of a device shows the call, but no app presents it yet.</summary>
    Notified,

    Ringing,

    /// <summary>Accepted; the meeting is being created.</summary>
    Provisioning,

    /// <summary>The meeting is there. It does not say that anybody is in it.</summary>
    Ready,

    // From here on final.
    Busy,
    Unavailable,
    Missed,
    Declined,
    Cancelled,
    Failed,
    Ended,
}

/// <summary>Why an accepted call got no meeting.</summary>
public enum CallFailure
{
    /// <summary>Meety has as many meetings as it may have.</summary>
    NoFreeMeeting,

    /// <summary>Every other reason. The operator finds it in the log.</summary>
    Unavailable,
}

/// <summary>Why a call that had a meeting is over. It says what a client does with a conversation that
/// is still going on: after <see cref="TimeLimit"/> it stays.</summary>
public enum CallEndReason
{
    /// <summary>One of the two has hung up.</summary>
    HungUp,

    /// <summary>Meety says that the meeting is over.</summary>
    MeetingOver,

    /// <summary>The call was ready as long as it may be. The two may still be talking.</summary>
    TimeLimit,

    /// <summary>The operator or the server has ended it.</summary>
    Other,
}

/// <summary>One attempt to reach somebody. Once it is final, only the people, type, times and
/// outcome are left.</summary>
[SuppressMessage("Naming", "CA1716", Justification = "A keyword in Visual Basic only.")]
public sealed class Call
{
    public required Guid Id { get; init; }

    public required CallType Type { get; init; }

    /// <summary><c>null</c> once this user has been removed. The other person keeps the call in the
    /// history, without a name. Before that the call has to be over. When nobody sees it any more, both are
    /// <c>null</c>, and it only counts in the sums for the operator.</summary>
    public required Guid? CallerId { get; init; }

    /// <inheritdoc cref="CallerId"/>
    public required Guid? RecipientId { get; init; }

    public required CallState State { get; set; }

    /// <summary>Grows with every change of the state.</summary>
    public required int Version { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The last change of the state.</summary>
    public required DateTimeOffset ChangedAt { get; set; }

    public DateTimeOffset? AcceptedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>When the present state ends by itself. Every state that is not final has one.</summary>
    public DateTimeOffset? Deadline { get; set; }

    public Guid? CallingDeviceId { get; set; }

    public Guid? AcceptingDeviceId { get; set; }

    /// <summary>When Meety was asked for a meeting. It is asked only once.</summary>
    public DateTimeOffset? MeetingRequestedAt { get; set; }

    /// <summary>The life of the call's meeting in Meety (<c>o_…</c>), whose id is the call's reference. Only while the call
    /// is <see cref="CallState.Ready"/>; <c>null</c> until Meety has said it. It lets nobody in.</summary>
    public string? MeetingOccurrence { get; set; }

    public CallFailure? Failure { get; set; }

    /// <summary>Only for <see cref="CallState.Ended"/>, and not for calls from before it was recorded.</summary>
    public CallEndReason? EndReason { get; set; }

    /// <summary>The caller does not want to see it in the history any more. Once both have cleared
    /// it, nothing says any more whose call it was.</summary>
    public bool ClearedByCaller { get; init; }

    public bool ClearedByRecipient { get; init; }

    /// <summary>The recipient has had this call in the history before their eyes. Of interest only if
    /// they missed it.</summary>
    public bool SeenByRecipient { get; init; }
}

/// <summary>The call that keeps a user busy. The user is the key, so the database itself prevents
/// two at once.</summary>
public sealed class ActiveCall
{
    public required Guid UserId { get; init; }

    public required Guid CallId { get; init; }
}

/// <summary>A device has said that it presents the call to its user.</summary>
public sealed class RingingReport
{
    public required Guid CallId { get; init; }

    public required Guid DeviceId { get; init; }

    public required DateTimeOffset At { get; init; }
}

/// <summary>Recognizes a start that a device sends again because it got no answer.</summary>
public sealed class StartRequest
{
    public required Guid DeviceId { get; init; }

    /// <summary>Chosen by the device.</summary>
    public required Guid RequestId { get; init; }

    public required Guid CallId { get; init; }

    public required Guid RecipientId { get; init; }

    public required CallType Type { get; init; }

    public Guid? EndedCallId { get; init; }
}
