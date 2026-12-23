using System.Diagnostics.Metrics;

namespace Meety.Nexus.Server.Diagnostics;

/// <summary>What Nexus counts and measures itself. The values of labels come from short, fixed lists, so there is
/// never a name, an ID or a text of a person among them.</summary>
public static class Metrics
{
    public const string MeterName = Traces.SourceName;

    private static readonly Meter Nexus = new(MeterName, ComponentIdentity.Current.Version);

    /// <summary>Labels: <c>type</c>, <c>outcome</c>.</summary>
    public static Counter<long> CallsEnded { get; } = Nexus.CreateCounter<long>("nexus.calls.ended", "{call}", "Calls that are over, by type and outcome");

    public static Histogram<double> TimeToRinging { get; } =
        Nexus.CreateHistogram<double>("nexus.calls.time_to_ringing", "s", "From the start of a call to the first device that reports ringing");

    /// <summary>Label: <c>outcome</c>.</summary>
    public static Histogram<double> MeetingRequests { get; } =
        Nexus.CreateHistogram<double>("nexus.meetings.request.duration", "s", "How long Meety took to create a meeting, or not to");

    /// <summary>Label: <c>outcome</c>.</summary>
    public static Counter<long> MediaCredentials { get; } =
        Nexus.CreateCounter<long>("nexus.meetings.media_credentials", "{request}", "Requests to Meety for media credentials, by outcome");

    public static Counter<long> MessagesSent { get; } = Nexus.CreateCounter<long>("nexus.messages.sent", "{message}", "Messages written in conversations");

    public static Counter<long> AttachmentsStored { get; } = Nexus.CreateCounter<long>("nexus.attachments.stored", "{file}", "Files uploaded and stored");

    public static Counter<long> AttachmentBytesStored { get; } = Nexus.CreateCounter<long>("nexus.attachments.stored.size", "By", "Bytes of files uploaded and stored");

    public static Counter<long> AttachmentsDeleted { get; } = Nexus.CreateCounter<long>("nexus.attachments.deleted", "{file}", "Files removed from the file store");

    public static Counter<long> AttachmentsLost { get; } = Nexus.CreateCounter<long>("nexus.attachments.lost", "{file}", "Files that the file store did not have any more");

    public static Counter<long> AttachmentsQuarantined { get; } = Nexus.CreateCounter<long>("nexus.attachments.quarantined", "{file}", "Objects without records set aside in the file store");

    public static UpDownCounter<long> StreamsOpen { get; } = Nexus.CreateUpDownCounter<long>("nexus.streams.open", "{stream}", "Event streams that are open now");

    /// <summary>Label: <c>reason</c>.</summary>
    public static Counter<long> StreamsClosed { get; } = Nexus.CreateCounter<long>("nexus.streams.closed", "{stream}", "Event streams that were closed, by reason");

    /// <summary>Labels: <c>kind</c> (web, desktop, android, ios, other, none) and <c>contract</c> (a served contract,
    /// older, newer, unknown, none), from the <c>Nexus-Client</c> header.</summary>
    public static Counter<long> ClientRequests { get; } = Nexus.CreateCounter<long>("nexus.client.requests", "{request}", "Requests to the Client API, by kind of client and contract");

    /// <summary>Labels: <c>who</c> (device, administrator, invited), <c>outcome</c>.</summary>
    public static Counter<long> SignIns { get; } = Nexus.CreateCounter<long>("nexus.sign_ins", "{attempt}", "Attempts to sign in, by outcome");

    /// <summary>Label: <c>outcome</c>.</summary>
    public static Counter<long> Mails { get; } = Nexus.CreateCounter<long>("nexus.mails", "{attempt}", "Attempts to deliver a mail, by outcome");

    /// <summary>Label: <c>action</c>.</summary>
    public static Counter<long> AdministrativeActions { get; } = Nexus.CreateCounter<long>("nexus.admin.actions", "{action}", "Administrative actions, by kind");

    public static Histogram<double> LockWaits { get; } =
        Nexus.CreateHistogram<double>("nexus.database.lock_wait", "s", "How long a change waited for the users involved");
}
