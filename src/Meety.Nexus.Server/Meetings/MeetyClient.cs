using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>The link of a meeting without a call, or why there is none.</summary>
public sealed record MeetingAnswer(string? Link, CallFailure? Failure);

/// <summary>The meeting of a call: its occurrence, or why there is none.</summary>
public sealed record CallMeetingAnswer(string? Occurrence, CallFailure? Failure);

public enum PlanningFailure
{
    /// <summary>Meety plans no meetings: it has no signing secret.</summary>
    Off,

    /// <summary>Meety does not take these times; <see cref="PlanningAnswer.Field"/> says which one.</summary>
    InvalidTimes,

    /// <summary>Meety was not reachable, or refused for another reason.</summary>
    Unavailable,
}

/// <summary>The link of a planned meeting, or why there is none.</summary>
public sealed record PlanningAnswer(string? Link, PlanningFailure? Failure, string? Field = null);

/// <summary>What Nexus knows about Meety, and since when.</summary>
/// <param name="Reachable">It answered.</param>
/// <param name="IntegrationApi">Whether it accepts requests for meetings from other programs; <c>null</c> if unknown.</param>
/// <param name="Version">Its version; <c>null</c> if unknown.</param>
/// <param name="CheckedAt">When Nexus asked.</param>
public sealed record MeetyState(bool Reachable, bool? IntegrationApi, string? Version, DateTimeOffset CheckedAt);

/// <summary>What Meety says about a meeting.</summary>
public enum MeetingPresence
{
    /// <summary>Meety does not answer, or not clearly. That is no sign that the meeting is over.</summary>
    NoAnswer,

    /// <summary>It exists. Perhaps nobody is in it.</summary>
    Running,

    /// <summary>Meety has no such meeting: it has ended, or never existed.</summary>
    Absent,
}

/// <summary>One connection in a meeting.</summary>
/// <param name="Participant">The same for one person in one meeting (<c>p_…</c>).</param>
/// <param name="Connection">One per admission (<c>c_…</c>).</param>
/// <param name="JoinedAt">When it entered.</param>
public sealed record MeetingConnection(string Participant, string Connection, DateTimeOffset JoinedAt);

/// <summary>A meeting as Meety sees it now.</summary>
/// <param name="Presence">Whether it runs; with <see cref="MeetingPresence.NoAnswer"/> nothing else is known.</param>
/// <param name="Occurrence">Only while it runs.</param>
/// <param name="PoliciesKnown">Meety can read its settings; otherwise it can only be ended.</param>
/// <param name="Connections">Only while it runs.</param>
/// <param name="Reason">For the log: names neither the meeting nor the key.</param>
/// <param name="Away">Without an answer: Meety did not answer at all, or cannot at the moment, so it would say nothing about
/// other meetings either.</param>
public sealed record MeetingStatus(
    MeetingPresence Presence, string? Occurrence, bool PoliciesKnown, IReadOnlyList<MeetingConnection> Connections, string Reason, bool Away = false)
{
    internal static MeetingStatus NoAnswer(string reason, bool away = false) => new(MeetingPresence.NoAnswer, null, false, [], reason, away);
}

/// <summary>A running meeting in Meety's listing.</summary>
public sealed record ListedMeeting(string Id, string Occurrence, DateTimeOffset CreatedAt, int Connections);

/// <summary>What one participant needs to enter a meeting without Meety's page.</summary>
/// <param name="ServerUrl">Of the media server.</param>
/// <param name="AccessToken">Whoever has it can enter the meeting under this name.</param>
/// <param name="ExpiresInSeconds">The time to enter.</param>
public sealed record MediaCredentials(string ServerUrl, string AccessToken, int ExpiresInSeconds);

/// <summary>What Meety's page does after the person leaves.</summary>
public enum LeaveAction
{
    Stay,
    Close,
    Return,
    CloseOrReturn,
}

/// <summary>A request to let one person in, as one connection.</summary>
/// <param name="Participant">Nexus's value for the person in this meeting: the same value gives the same participant.</param>
/// <param name="DisplayName">The name the others see.</param>
/// <param name="Credentials">Media credentials instead of a link for Meety's page.</param>
/// <param name="Camera">Link only: on when entering.</param>
/// <param name="Microphone">Link only: on when entering.</param>
/// <param name="Sound">Link only: the others are heard from the start.</param>
/// <param name="JoinDirectly">Link only: without Meety's pre-join screen.</param>
/// <param name="ExpiresIn">Link only: how long it can be used to enter.</param>
/// <param name="OnLeave">Link only.</param>
/// <param name="ReturnUrl">Link only, with a returning <paramref name="OnLeave"/>.</param>
public sealed record AdmissionRequest(
    string Participant, string DisplayName, bool Credentials = false, bool Camera = false, bool Microphone = false, bool Sound = true,
    bool JoinDirectly = false, TimeSpan? ExpiresIn = null, LeaveAction OnLeave = LeaveAction.Stay, Uri? ReturnUrl = null);

public enum AdmissionFailure
{
    /// <summary>The meeting does not run.</summary>
    Absent,

    /// <summary>No place now, or the participant has the most connections allowed.</summary>
    Full,

    /// <summary>Meety asks to come back a little later.</summary>
    Busy,

    /// <summary>Meety was not reachable, refused, or cannot read the meeting's settings.</summary>
    Unavailable,
}

/// <summary>An admission, or why there is none.</summary>
/// <param name="Link">For Meety's page; never logged.</param>
/// <param name="Credentials">For a client of one's own.</param>
/// <param name="Connection">The connection this admission makes.</param>
/// <param name="Failure">Why there is none.</param>
/// <param name="Participant">Meety's id of the person in this meeting (<c>p_…</c>): its status lists connections under it.</param>
public sealed record AdmissionAnswer(string? Link, MediaCredentials? Credentials, string? Connection, AdmissionFailure? Failure, string? Participant = null)
{
    internal static AdmissionAnswer Failed(AdmissionFailure failure) => new(null, null, null, failure);
}

/// <summary>How a call's meeting is created.</summary>
/// <param name="Reference">Nexus's name for it, the meeting's id.</param>
/// <param name="CreateBefore">The call's provisioning deadline: Meety creates nothing later.</param>
/// <param name="MaxDuration">The meeting ends at the latest after this; <c>null</c>: Meety's maximum.</param>
public sealed record CallMeetingRequest(string Reference, DateTimeOffset CreateBefore, TimeSpan? MaxDuration);

public enum MeetingRequestResult
{
    Created,
    NoFreeMeeting,

    /// <summary>Meety was not reachable, busy for too long, or could not create it.</summary>
    Unavailable,
}

/// <param name="At">When the answer came.</param>
/// <param name="Result">What became of it.</param>
public sealed record LastMeetingRequest(DateTimeOffset At, MeetingRequestResult Result);

/// <summary>Asks Meety for meetings, with nothing but its published integration API.</summary>
public sealed partial class MeetyClient : IDisposable
{
    /// <summary>How long a call's meeting waits for its first connection.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(120);

    /// <summary>How long a call's meeting stays after the last connection has left.</summary>
    public static readonly TimeSpan DepartureTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Connections of a call's meeting: a few devices of each of the two.</summary>
    public const int MaxConnections = 8;

    private const string ServerBusy = "urn:meety:server-busy";
    private const string InvalidSchedule = "urn:meety:invalid-schedule";
    private const string ConferenceNotFound = "urn:meety:conference-not-found";
    private const string ConferenceFull = "urn:meety:conference-full";
    private const string ParticipantLimit = "urn:meety:participant-limit";
    private const string ReferenceConflict = "urn:meety:reference-conflict";
    private const string TooLate = "urn:meety:too-late";
    private const string PoliciesUnknown = "urn:meety:policies-unknown";
    private const string InvalidMeeting = "urn:meety:invalid-meeting";

    /// <summary>Slightly longer than Meety itself waits for LiveKit.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CheckPatience = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StatusPatience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AdmissionPatience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BusyPause = TimeSpan.FromSeconds(2);

    /// <summary>Repeating is safe, but somebody is waiting: after this many, the call fails.</summary>
    private const int Attempts = 3;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _http;
    private readonly Uri _meety;
    private readonly AuthenticationHeaderValue _key;
    private readonly TimeProvider _time;
    private readonly ILogger<MeetyClient> _logger;
    private int _reportedOld;

    public MeetyClient(IOptions<MeetyOptions> options, TimeProvider time, ILogger<MeetyClient> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _meety = options.Value.PublicAddress;
        _time = time;
        _logger = logger;
#pragma warning disable CA2000 // The client disposes it.
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false, // The key goes to Meety and nowhere else.
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
#pragma warning restore CA2000
        _http = new HttpClient(handler)
        {
            BaseAddress = options.Value.ApiAddress,
            Timeout = Timeout.InfiniteTimeSpan, // Each request has its own limit.
            MaxResponseContentBufferSize = 64 * 1024,
        };
        _key = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
    }

    /// <summary>Since the start of this server; <c>null</c> if there was none.</summary>
    public LastMeetingRequest? LastRequest { get; private set; }

    /// <summary>The meeting's id in Meety for a call.</summary>
    public static string ReferenceOf(Guid call) => MeetingEnd.ReferenceOf(call);

    /// <summary>Creates the restricted meeting of a call, or finds the one running under its reference. Repeating is safe:
    /// Meety creates nothing after <see cref="CallMeetingRequest.CreateBefore"/>, and finds the meeting again before.</summary>
    /// <param name="request">What to create.</param>
    /// <param name="stopping">Ends the request and the waiting.</param>
    public async Task<CallMeetingAnswer> CreateForCallAsync(CallMeetingRequest request, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(request);
        CreateBody wanted = new(
            request.Reference, "restricted", request.CreateBefore, (int)StartTimeout.TotalSeconds, (int)DepartureTimeout.TotalSeconds, MaxConnections,
            request.MaxDuration is { } most ? (int)Math.Ceiling(most.TotalMinutes) : null);
        (string? body, CallFailure? failure) = await CreatePatientlyAsync(wanted, request.CreateBefore, stopping).ConfigureAwait(false);
        return failure is null && Text(body!, "occurrence") is { Length: > 0 } occurrence
            ? new CallMeetingAnswer(occurrence, null)
            : new CallMeetingAnswer(null, failure ?? Unusable());
    }

    /// <summary>Creates an open meeting without a call: its common link is passed on, so everybody decides about their own
    /// devices on Meety's page. Nobody joining ends it by itself.</summary>
    /// <param name="deadline">There is no waiting beyond it.</param>
    /// <param name="stopping">Ends the request and the waiting.</param>
    public async Task<MeetingAnswer> CreateOpenAsync(DateTimeOffset deadline, CancellationToken stopping)
    {
        (string? body, CallFailure? failure) = await CreatePatientlyAsync(null, deadline, stopping).ConfigureAwait(false);
        if (failure is not null)
        {
            return new MeetingAnswer(null, failure);
        }

        string? link = Text(body!, "link");
        if (MeetingLinks.IsAdmission(_meety, link))
        {
            return new MeetingAnswer(link, null);
        }

        ForeignLink(_logger, $"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)}");
        return new MeetingAnswer(null, CallFailure.Unavailable);
    }

    /// <summary>A link for a meeting at a planned time. Meety creates nothing now and keeps nothing; the link starts
    /// the meeting when somebody joins from shortly before the start until the end. It cannot be withdrawn.</summary>
    public async Task<PlanningAnswer> ScheduleAsync(DateTimeOffset startsAt, DateTimeOffset endsAt, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        try
        {
            using HttpResponseMessage response = await SendAsync(HttpMethod.Post, "/integration/v1/scheduled-meetings", new Schedule(startsAt, endsAt), limit.Token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            switch (response.StatusCode, Text(body, "type"))
            {
                case (HttpStatusCode.Created, _):
                    string? link = Text(body, "url");
                    if (MeetingLinks.LeadsTo(_meety, link, Text(body, "key")))
                    {
                        return new PlanningAnswer(link, null);
                    }

                    ForeignLink(_logger, $"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)}");
                    return new PlanningAnswer(null, PlanningFailure.Unavailable);
                case (HttpStatusCode.BadRequest, InvalidSchedule):
                    return new PlanningAnswer(null, PlanningFailure.InvalidTimes, Text(body, "field"));
                case (HttpStatusCode.NotFound, _):
                    PlansNothing(_logger);
                    return new PlanningAnswer(null, PlanningFailure.Off);
                case ( >= HttpStatusCode.InternalServerError, _):
                    NotCreated(_logger, (int)response.StatusCode);
                    return new PlanningAnswer(null, PlanningFailure.Unavailable);
                default:
                    Refused(_logger, (int)response.StatusCode, WhyRefused(response.StatusCode));
                    return new PlanningAnswer(null, PlanningFailure.Unavailable);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            return new PlanningAnswer(null, PlanningFailure.Unavailable);
        }
    }

    /// <summary>Asks for nothing that Meety would have to create, and without using the key for it.</summary>
    public async Task<MeetyState> CheckAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckPatience);
        (HttpStatusCode? status, string body) = await LookAsync("/system/component-identity", limit.Token).ConfigureAwait(false);
        if (status is null)
        {
            return new MeetyState(false, null, null, _time.GetUtcNow());
        }

        // Meety describes the API exactly while it is switched on, also to somebody without a key.
        (HttpStatusCode? integration, _) = await LookAsync("/integration/openapi/v1.json", limit.Token).ConfigureAwait(false);
        bool? on = integration switch
        {
            HttpStatusCode.NotFound => false,
            HttpStatusCode.OK => true,
            _ => null,
        };
        string? version = status is HttpStatusCode.OK ? Text(body, "version") : null;
        if (MeetyVersion.IsTooOld(version) && Interlocked.Exchange(ref _reportedOld, 1) == 0)
        {
            TooOld(_logger, version!, MeetyVersion.Oldest);
        }

        return new MeetyState(true, on, version, _time.GetUtcNow());
    }

    /// <summary>Whether a meeting runs, its occurrence and who is connected. Asking does not keep it alive.</summary>
    /// <param name="id">The meeting's id.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    public async Task<MeetingStatus> StatusAsync(string id, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(StatusPatience);
        (HttpStatusCode? status, string body) = await LookAsync($"/integration/v1/meetings/{Uri.EscapeDataString(id)}", limit.Token, _key).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (status is not HttpStatusCode.OK)
        {
            return MeetingStatus.NoAnswer(
                status is { } answered ? $"status {(int)answered}" : "no answer",
                status is null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError);
        }

        return Text(body, "state") switch
        {
            "absent" => new MeetingStatus(MeetingPresence.Absent, null, false, [], "absent"),
            "running" when Text(body, "occurrence") is { Length: > 0 } occurrence && Connections(body) is { } connections =>
                new MeetingStatus(MeetingPresence.Running, occurrence, Text(body, "policies") == "known", connections, "running"),
            _ => MeetingStatus.NoAnswer("status 200, but unclear"),
        };
    }

    /// <summary>The running meetings of this integration, Nexus's own. <c>null</c> if Meety does not answer clearly.</summary>
    public async Task<IReadOnlyList<ListedMeeting>?> ListAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(StatusPatience);
        (HttpStatusCode? status, string body) = await LookAsync("/integration/v1/meetings", limit.Token, _key).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return status is HttpStatusCode.OK
            ? Read(body, "meetings", value => value.ValueKind is JsonValueKind.Array ? Listed(value) : null)
            : null;
    }

    /// <summary>Lets one person in, as one connection: a link for Meety's page, or media credentials.</summary>
    /// <param name="id">The meeting's id.</param>
    /// <param name="admission">Who, and how.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    public async Task<AdmissionAnswer> AdmitAsync(string id, AdmissionRequest admission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(admission);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(AdmissionPatience);
        AdmissionAnswer answer;
        try
        {
            AdmissionBody body = admission.Credentials
                ? new AdmissionBody("credentials", admission.Participant, admission.DisplayName)
                : new AdmissionBody(
                    "link", admission.Participant, admission.DisplayName, admission.Camera, admission.Microphone, admission.Sound, admission.JoinDirectly,
                    admission.ExpiresIn is { } expires ? (int)expires.TotalSeconds : null, admission.OnLeave, admission.ReturnUrl?.ToString());
            using HttpResponseMessage response = await SendAsync(HttpMethod.Post, $"/integration/v1/meetings/{Uri.EscapeDataString(id)}/admissions", body, limit.Token)
                .ConfigureAwait(false);
            string given = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);

            // The way back is a comfort: without the web client among Meety's return origins, the page closes instead.
            if (response.StatusCode is HttpStatusCode.BadRequest && admission.ReturnUrl is not null && Text(given, "field") is "returnUrl")
            {
                NoWayBack(_logger, admission.ReturnUrl.GetLeftPart(UriPartial.Authority));
                return await AdmitAsync(id, admission with { OnLeave = LeaveAction.Close, ReturnUrl = null }, cancellationToken).ConfigureAwait(false);
            }

            answer = Admission(response.StatusCode, given, admission.Credentials);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            answer = AdmissionAnswer.Failed(AdmissionFailure.Unavailable);
        }

        Metrics.Admissions.Add(1, new KeyValuePair<string, object?>("outcome", answer.Failure?.ToString() ?? "Given"));
        return answer;
    }

    /// <summary>Ends a meeting: everyone connected leaves. With <paramref name="occurrence"/>, a later meeting under the same id is
    /// left alone (best effort).</summary>
    /// <returns><c>true</c> once Meety has answered that it is done, also when the meeting no longer ran.</returns>
    public Task<bool> EndAsync(string id, string? occurrence, CancellationToken cancellationToken) =>
        DeleteAsync($"/integration/v1/meetings/{Uri.EscapeDataString(id)}" + (occurrence is null ? string.Empty : $"?occurrence={Uri.EscapeDataString(occurrence)}"),
            cancellationToken);

    /// <summary>Disconnects one connection; it withdraws nothing.</summary>
    /// <returns><c>true</c> once Meety has answered that it is done.</returns>
    public Task<bool> RemoveConnectionAsync(string id, string connection, CancellationToken cancellationToken) =>
        DeleteAsync($"/integration/v1/meetings/{Uri.EscapeDataString(id)}/connections/{Uri.EscapeDataString(connection)}", cancellationToken);

    public void Dispose() => _http.Dispose();

    private async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        try
        {
            using HttpResponseMessage response = await SendAsync(HttpMethod.Delete, path, null, limit.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NoContent)
            {
                return true;
            }

            NotEnded(_logger, (int)response.StatusCode);
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            return false;
        }
    }

    private AdmissionAnswer Admission(HttpStatusCode status, string body, bool credentials)
    {
        if (status is HttpStatusCode.OK)
        {
            string? connection = Text(body, "connection");
            if (credentials)
            {
                if (Read(body, "credentials", value => value.ValueKind is JsonValueKind.Object ? value.GetRawText() : null) is { } given
                    && Text(given, "serverUrl") is { } server && IsMediaServer(server) && Text(given, "accessToken") is { Length: > 0 } token
                    && Read<int?>(given, "expiresInSeconds", value => value.ValueKind is JsonValueKind.Number && value.TryGetInt32(out int seconds) ? seconds : null) is { } left and > 0)
                {
                    return new AdmissionAnswer(null, new MediaCredentials(server, token, left), connection, null, Text(body, "participant"));
                }
            }
            else if (Text(body, "link") is { } link)
            {
                if (MeetingLinks.IsAdmission(_meety, link))
                {
                    return new AdmissionAnswer(link, null, connection, null, Text(body, "participant"));
                }

                ForeignLink(_logger, $"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)}");
                return AdmissionAnswer.Failed(AdmissionFailure.Unavailable);
            }

            UnusableAdmission(_logger);
            return AdmissionAnswer.Failed(AdmissionFailure.Unavailable);
        }

        switch (status, Text(body, "type"))
        {
            case (HttpStatusCode.ServiceUnavailable, ServerBusy):
                return AdmissionAnswer.Failed(AdmissionFailure.Busy);
            case ( >= HttpStatusCode.InternalServerError, _):
                NoAdmission(_logger, (int)status, "it cannot at the moment");
                return AdmissionAnswer.Failed(AdmissionFailure.Unavailable);
            case (HttpStatusCode.NotFound, ConferenceNotFound): // Perhaps the call ends in a moment. The watcher finds out.
                NoAdmission(_logger, (int)status, "the meeting is not running");
                return AdmissionAnswer.Failed(AdmissionFailure.Absent);
            case (HttpStatusCode.Conflict, ConferenceFull or ParticipantLimit):
                NoAdmission(_logger, (int)status, "the meeting is full");
                return AdmissionAnswer.Failed(AdmissionFailure.Full);
            case (HttpStatusCode.Conflict, PoliciesUnknown):
                NoAdmission(_logger, (int)status, "it cannot read the meeting's settings any more");
                return AdmissionAnswer.Failed(AdmissionFailure.Unavailable);
            default:
                AdmissionRefused(_logger, (int)status, status switch
                {
                    HttpStatusCode.NotFound => $"it is older than {MeetyVersion.Oldest}, or its integration API is switched off",
                    HttpStatusCode.BadRequest => $"it does not take the request (field {Text(body, "field") ?? "unknown"}); check its return origins",
                    _ => WhyRefused(status),
                });
                return AdmissionAnswer.Failed(AdmissionFailure.Unavailable);
        }
    }

    /// <summary>The media server can have any host. It is encrypted wherever Meety itself is.</summary>
    private bool IsMediaServer(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? server) && server.UserInfo.Length == 0
        && (server.Scheme == Uri.UriSchemeWss || (server.Scheme == Uri.UriSchemeWs && _meety.Scheme == Uri.UriSchemeHttp));

    private static string WhyRefused(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => $"the key in {MeetyOptions.SectionName}:{nameof(MeetyOptions.ApiKey)} is wrong",
        HttpStatusCode.NotFound => "its integration API is switched off, or the address is wrong",
        HttpStatusCode.TooManyRequests => "there were too many requests with a wrong key",
        _ => "its version does not fit this version of Nexus",
    };

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative))
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: Json),
        };
        request.Headers.Authorization = _key;
        return await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(HttpStatusCode? Status, string Body)> LookAsync(string path, CancellationToken cancellationToken, AuthenticationHeaderValue? key = null)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.Authorization = key;
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            return (null, string.Empty);
        }
    }

    /// <summary>Repeats on "busy", on a failure of Meety and on no answer, a few times while the deadline allows: Meety finds
    /// the meeting again, so nothing stays behind.</summary>
    /// <returns>The answer's body, or why there is none.</returns>
    private async Task<(string? Body, CallFailure? Failure)> CreatePatientlyAsync(CreateBody? body, DateTimeOffset deadline, CancellationToken stopping)
    {
        long began = Stopwatch.GetTimestamp();
        (string? Body, CallFailure? Failure) answer;
        for (int attempt = 1; ; attempt++)
        {
            (answer, TimeSpan? pause, string? beyondLimit) = await CreateAsync(body, deadline, stopping).ConfigureAwait(false);
            if (beyondLimit is not null && body is not null)
            {
                // The operator's limit is lower than what Nexus asks for: Meety's own limit applies then.
                BeyondLimit(_logger, beyondLimit);
                body = beyondLimit == "maxConnections" ? body with { MaxConnections = null } : body with { MaxDurationMinutes = null };
                attempt--;
                continue;
            }

            if (pause is not { } wait)
            {
                break;
            }

            if (attempt >= Attempts || _time.GetUtcNow() + wait >= deadline)
            {
                StillBusy(_logger);
                break;
            }

            await Task.Delay(wait, _time, stopping).ConfigureAwait(false);
        }

        MeetingRequestResult result = answer.Failure switch
        {
            null => MeetingRequestResult.Created,
            CallFailure.NoFreeMeeting => MeetingRequestResult.NoFreeMeeting,
            _ => MeetingRequestResult.Unavailable,
        };
        LastRequest = new LastMeetingRequest(_time.GetUtcNow(), result);
        Metrics.MeetingRequests.Record(Stopwatch.GetElapsedTime(began).TotalSeconds, new KeyValuePair<string, object?>("outcome", result.ToString()));
        return answer;
    }

    /// <returns>A pause if Meety should be asked again after it; a limit to leave out if it is beyond the operator's.</returns>
    private async Task<((string? Body, CallFailure? Failure) Answer, TimeSpan? Pause, string? BeyondLimit)> CreateAsync(
        CreateBody? body, DateTimeOffset deadline, CancellationToken stopping)
    {
        TimeSpan left = deadline - _time.GetUtcNow();
        if (left <= TimeSpan.Zero)
        {
            return ((null, CallFailure.Unavailable), null, null);
        }

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(left < Patience ? left : Patience);
        try
        {
            using HttpResponseMessage response = await SendAsync(HttpMethod.Post, "/integration/v1/meetings", body, limit.Token).ConfigureAwait(false);
            string answer = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            switch (response.StatusCode, Text(answer, "type"))
            {
                case (HttpStatusCode.Created or HttpStatusCode.OK, _):
                    return ((answer, null), null, null);
                case (HttpStatusCode.BadRequest, InvalidMeeting) when body is not null && Text(answer, "field") is "maxConnections" or "maxDurationMinutes":
                    return ((null, CallFailure.Unavailable), null, Text(answer, "field"));
                case (HttpStatusCode.ServiceUnavailable, ServerBusy):
                    return ((null, CallFailure.NoFreeMeeting), response.Headers.RetryAfter?.Delta ?? BusyPause, null);
                case ( >= HttpStatusCode.InternalServerError, _):
                    // The media server did not answer; repeating is safe.
                    NotCreated(_logger, (int)response.StatusCode);
                    return ((null, CallFailure.Unavailable), BusyPause, null);
                case (HttpStatusCode.Conflict, ReferenceConflict):
                    Conflict(_logger);
                    return ((null, CallFailure.Unavailable), null, null);
                case (HttpStatusCode.Gone, TooLate):
                    return ((null, CallFailure.Unavailable), null, null);
                default:
                    Refused(_logger, (int)response.StatusCode, WhyRefused(response.StatusCode));
                    return ((null, CallFailure.Unavailable), null, null);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !stopping.IsCancellationRequested))
        {
            // A meeting may exist all the same: asking again finds it.
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            return ((null, CallFailure.Unavailable), BusyPause, null);
        }
    }

    private CallFailure Unusable()
    {
        UnusableMeeting(_logger);
        return CallFailure.Unavailable;
    }

    private static List<MeetingConnection>? Connections(string body) =>
        Read(body, "connections", value =>
        {
            if (value.ValueKind is not JsonValueKind.Array)
            {
                return null;
            }

            List<MeetingConnection> connections = [];
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind is not JsonValueKind.Object || Field(item, "participant") is not { } participant || Field(item, "connection") is not { } connection
                    || !DateTimeOffset.TryParse(Field(item, "joinedAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset joinedAt))
                {
                    return null;
                }

                connections.Add(new MeetingConnection(participant, connection, joinedAt));
            }

            return connections;
        });

    private static List<ListedMeeting>? Listed(JsonElement meetings)
    {
        List<ListedMeeting> listed = [];
        foreach (JsonElement item in meetings.EnumerateArray())
        {
            if (item.ValueKind is not JsonValueKind.Object || Field(item, "id") is not { } id || Field(item, "occurrence") is not { } occurrence
                || !DateTimeOffset.TryParse(Field(item, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset createdAt)
                || !item.TryGetProperty("connections", out JsonElement count) || count.ValueKind is not JsonValueKind.Number || !count.TryGetInt32(out int connections))
            {
                return null;
            }

            listed.Add(new ListedMeeting(id, occurrence, createdAt, connections));
        }

        return listed;
    }

    private static string? Field(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    /// <summary>One text from the answer. Everything else in it is ignored, as Meety asks.</summary>
    private static string? Text(string body, string name) =>
        Read(body, name, value => value.ValueKind is JsonValueKind.String ? value.GetString() : null);

    private static T? Read<T>(string body, string name, Func<JsonElement, T?> read)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind is JsonValueKind.Object && document.RootElement.TryGetProperty(name, out JsonElement value) ? read(value) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private sealed record CreateBody(
        string Reference, string Access, DateTimeOffset CreateBefore, int StartTimeoutSeconds, int DepartureTimeoutSeconds, int? MaxConnections,
        int? MaxDurationMinutes);

    private sealed record AdmissionBody(
        string Deliver, string Participant, string DisplayName, bool? Camera = null, bool? Microphone = null, bool? Sound = null, bool? JoinDirectly = null,
        int? ExpiresInSeconds = null, LeaveAction? OnLeave = null, string? ReturnUrl = null);

    private sealed record Schedule(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Warning, Message = "Meety did not create the meeting after several attempts, or not in time")]
    private static partial void StillBusy(ILogger logger);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning, Message = "Meety could not create a meeting (status {Status})")]
    private static partial void NotCreated(ILogger logger, int status);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Warning, Message = "Meety cannot be reached: {Reason}")]
    private static partial void NotReachable(ILogger logger, string reason);

    [LoggerMessage(EventId = 4004, Level = LogLevel.Error, Message = "Meety refuses to create meetings (status {Status}): {Reason}")]
    private static partial void Refused(ILogger logger, int status, string reason);

    [LoggerMessage(EventId = 4005, Level = LogLevel.Error, Message = "Meety answered with a link that does not lead to its page at the address in {Setting}. It is not used")]
    private static partial void ForeignLink(ILogger logger, string setting);

    [LoggerMessage(EventId = 4006, Level = LogLevel.Warning, Message = "Meety lets nobody in (status {Status}): {Reason}")]
    private static partial void NoAdmission(ILogger logger, int status, string reason);

    [LoggerMessage(EventId = 4007, Level = LogLevel.Error, Message = "Meety refuses admissions (status {Status}): {Reason}")]
    private static partial void AdmissionRefused(ILogger logger, int status, string reason);

    [LoggerMessage(EventId = 4008, Level = LogLevel.Error,
        Message = "Meety answered with an admission that is incomplete, leads elsewhere, or names a media server that is not encrypted. It is not used")]
    private static partial void UnusableAdmission(ILogger logger);

    [LoggerMessage(EventId = 4009, Level = LogLevel.Warning, Message = "Meety {Version} is older than this Nexus needs. Update it to {Needed} or later")]
    private static partial void TooOld(ILogger logger, string version, string needed);

    [LoggerMessage(EventId = 4010, Level = LogLevel.Warning, Message = "Meety plans no meetings: it has no signing secret, or its integration API is off")]
    private static partial void PlansNothing(ILogger logger);

    [LoggerMessage(EventId = 4011, Level = LogLevel.Error, Message = "Meety has a meeting under a call's reference with other settings. The call gets no meeting")]
    private static partial void Conflict(ILogger logger);

    [LoggerMessage(EventId = 4012, Level = LogLevel.Error, Message = "Meety answered a creation without an occurrence. The call gets no meeting")]
    private static partial void UnusableMeeting(ILogger logger);

    [LoggerMessage(EventId = 4014, Level = LogLevel.Warning, Message = "Meety's operator allows less than Nexus asks for ({Field}); Meety's limit applies")]
    private static partial void BeyondLimit(ILogger logger, string field);

    [LoggerMessage(EventId = 4015, Level = LogLevel.Warning,
        Message = "Meety does not return to {Origin} after a meeting; its page closes instead. Add it to Meety:Integrations:N:ReturnOrigins there")]
    private static partial void NoWayBack(ILogger logger, string origin);

    [LoggerMessage(EventId = 4013, Level = LogLevel.Warning, Message = "Meety did not end a meeting or a connection (status {Status}); trying again")]
    private static partial void NotEnded(ILogger logger, int status);
}
