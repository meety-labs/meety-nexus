using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Answers like Meety's integration API, or like a test wants it: it keeps running meetings by id, with an
/// occurrence each, and lets people in with links and credentials. Whether the real one does the same is the question of
/// <see cref="MeetyContractTests"/>.</summary>
internal sealed class FakeMeety : IAsyncDisposable
{
    public const string PublicUrl = "https://meet.test";
    public const string Key = "key-that-no-log-contains-0123456789";

    public const string Token = "token-that-no-log-contains-0123456789";

    /// <summary>What every admission link carries after <c>#</c>; no log may contain it.</summary>
    public const string Admission = "admission-that-no-log-contains";

    private readonly WebApplication _app;
    private int _created;
    private int _admitted;
    private int _atOnce;
    private int _mostAtOnce;

    private FakeMeety(WebApplication app) => _app = app;

    /// <summary>Method, path, authorization and body of every request to create a meeting.</summary>
    public ConcurrentQueue<string> Requests { get; } = [];

    /// <summary>The questions whether a meeting runs, and the listings.</summary>
    public ConcurrentQueue<string> Questions { get; } = [];

    /// <summary>The requests for admissions, like <see cref="Requests"/>.</summary>
    public ConcurrentQueue<string> CredentialRequests { get; } = [];

    /// <summary>The requests to end a meeting or remove a connection, like <see cref="Requests"/>.</summary>
    public ConcurrentQueue<string> Ends { get; } = [];

    /// <summary>The meetings it has created and that run: id and occurrence.</summary>
    public ConcurrentDictionary<string, string> Meetings { get; } = new(StringComparer.Ordinal);

    /// <summary>The meetings it has ended. Every other id runs, with <see cref="AnyOccurrence"/>: tests that make a call
    /// ready in the database find its meeting.</summary>
    public ConcurrentDictionary<string, bool> Ended { get; } = new(StringComparer.Ordinal);

    public const string AnyOccurrence = "o_any";

    /// <summary>As if the web client were not among the integration's return origins.</summary>
    public bool RefuseReturns { get; set; }

    /// <summary>When the listing says a meeting was created; without an entry, long ago.</summary>
    public ConcurrentDictionary<string, DateTimeOffset> CreatedAt { get; } = new(StringComparer.Ordinal);

    /// <summary>The occurrence the listing shows instead of the running one, as a stale listing would.</summary>
    public ConcurrentDictionary<string, string> Listed { get; } = new(StringComparer.Ordinal);

    /// <summary>The connections that a status lists, by meeting id.</summary>
    public ConcurrentDictionary<string, object[]> Connections { get; } = new(StringComparer.Ordinal);

    public string ApiUrl => _app.Urls.Single();

    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    /// <summary>Runs instead of creating a meeting.</summary>
    public Func<HttpContext, Task>? Answer { get; set; }

    /// <summary>Answers the questions. Without it, a meeting runs while it is in <see cref="Meetings"/>.</summary>
    public Func<HttpContext, Task>? AnswerQuestion { get; set; }

    /// <summary>Answers requests for admissions. Without it, everybody gets in to a running meeting.</summary>
    public Func<HttpContext, Task>? AnswerCredentials { get; set; }

    /// <summary>Answers requests to end a meeting or remove a connection. Without it, Meety does it and answers <c>204</c>.</summary>
    public Func<HttpContext, Task>? AnswerEnd { get; set; }

    /// <param name="address">That of one that has gone, to come back in its place.</param>
    public static async Task<FakeMeety> StartAsync(string address = "http://127.0.0.1:0")
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(address);
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        FakeMeety meety = new(app);
        app.Run(meety.HandleAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return meety;
    }

    public void Configure(WebApplicationBuilder nexus) => nexus.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Nexus:Meety:ApiUrl"] = ApiUrl,
        ["Nexus:Meety:PublicUrl"] = PublicUrl,
        ["Nexus:Meety:ApiKey"] = Key,
    });

    public static Func<HttpContext, Task> Problem(int status, string? type, int? retryAfter = null, string? field = null) => async context =>
    {
        context.Response.StatusCode = status;
        if (status is StatusCodes.Status302Found)
        {
            context.Response.Headers.Location = "/elsewhere";
        }

        if (retryAfter is { } seconds)
        {
            context.Response.Headers.RetryAfter = $"{seconds}";
        }

        await context.Response.WriteAsJsonAsync(new { type, status, field }, (JsonSerializerOptions?)null, "application/problem+json");
    };

    /// <summary>An open meeting with its common link, as Meety answers a creation without a body.</summary>
    public static Func<HttpContext, Task> Created(string? link, string occurrence = "o_test") => async context =>
    {
        context.Response.StatusCode = StatusCodes.Status201Created;
        await context.Response.WriteAsJsonAsync(new
        {
            id = "m_test",
            occurrence,
            access = "open",
            createdAt = DateTimeOffset.UnixEpoch,
            endsBy = DateTimeOffset.UnixEpoch,
            link,
            somethingNew = new { a = 1 },
        });
    };

    /// <summary>A status: running, with an occurrence, or absent.</summary>
    public static Func<HttpContext, Task> Running(bool running, string occurrence = "o_test") => context =>
        context.Response.WriteAsJsonAsync(running
            ? new { id = "x", state = "running", occurrence, createdAt = DateTimeOffset.UnixEpoch, policies = "known", connections = Array.Empty<object>(), somethingNew = new { a = 1 } }
            : (object)new { id = "x", state = "absent", somethingNew = new { a = 1 } });

    /// <summary>An admission with media credentials.</summary>
    public static Func<HttpContext, Task> Credentials(
        string? serverUrl = "wss://rtc.test", string? accessToken = Token, int? expiresInSeconds = 300, string participant = "p_test") => context =>
        context.Response.WriteAsJsonAsync(new
        {
            participant,
            connection = "c_test",
            expiresAt = DateTimeOffset.UnixEpoch,
            link = (string?)null,
            credentials = new { serverUrl, accessToken, expiresInSeconds },
            somethingNew = new { a = 1 },
        });

    /// <summary>A link for a planned meeting; its key is the last part.</summary>
    public static Func<HttpContext, Task> Planned(string? url) => async context =>
    {
        context.Response.StatusCode = StatusCodes.Status201Created;
        await context.Response.WriteAsJsonAsync(new { key = url?.Split('/')[^1], url, somethingNew = new { a = 1 } });
    };

    /// <summary>Creates a meeting, or finds the running one under the same reference, as Meety does.</summary>
    public async Task CreateAsync(HttpContext context)
    {
        string body = context.Items["body"] as string ?? string.Empty;
        string? reference = Read(body, "reference");
        string id = reference ?? $"m_{Interlocked.Increment(ref _created)}";
        bool created = false;
        string occurrence = Meetings.GetOrAdd(id, _ =>
        {
            created = true;
            return $"o_{Interlocked.Increment(ref _created)}";
        });
        Ended.TryRemove(id, out _);
        bool open = Read(body, "access") is null or "open";
        context.Response.StatusCode = created ? StatusCodes.Status201Created : StatusCodes.Status200OK;
        await context.Response.WriteAsJsonAsync(new
        {
            id,
            occurrence,
            access = open ? "open" : "restricted",
            createdAt = DateTimeOffset.UnixEpoch,
            endsBy = DateTimeOffset.UnixEpoch,
            link = open ? $"{PublicUrl}/join#{Admission}-{id}" : null,
            somethingNew = new { a = 1 },
        });
    }

    /// <summary>Meety's id for a participant value of Nexus, in every meeting.</summary>
    public static string ParticipantOf(string value) => $"p_{value}";

    /// <summary>Who is in a call's meeting now, as its status lists them: <c>caller</c>, <c>recipient</c>, each once per connection.</summary>
    public void Present(Guid call, params string[] participants) =>
        Connections[$"call:{call:N}"] = [.. participants.Select((participant, index) =>
            (object)new { participant = ParticipantOf(participant), connection = $"c_{participant}_{index}", joinedAt = DateTimeOffset.UnixEpoch })];

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync(new CancellationToken(true));
        await _app.DisposeAsync();
    }

    private static string? Read(string body, string name)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind is JsonValueKind.Object && document.RootElement.TryGetProperty(name, out JsonElement value)
                && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string IdOf(HttpContext context) => Uri.UnescapeDataString(context.Request.Path.Value!.Split('/')[4]);

    private async Task StatusAsync(HttpContext context)
    {
        string id = IdOf(context);
        string? occurrence = Meetings.TryGetValue(id, out string? created) ? created : Ended.ContainsKey(id) ? null : AnyOccurrence;
        await context.Response.WriteAsJsonAsync(occurrence is not null
            ? new
            {
                id,
                state = "running",
                occurrence,
                createdAt = DateTimeOffset.UnixEpoch,
                policies = "known",
                access = "restricted",
                endsBy = DateTimeOffset.UnixEpoch,
                connections = Connections.TryGetValue(id, out object[]? connections) ? connections : [],
            }
            : (object)new { id, state = "absent" });
    }

    /// <summary>The listing as Meety answers it.</summary>
    public Task ListingAsync(HttpContext context) => context.Response.WriteAsJsonAsync(new
    {
        meetings = Meetings.Select(meeting => new
        {
            id = meeting.Key,
            occurrence = Listed.TryGetValue(meeting.Key, out string? listed) ? listed : meeting.Value,
            createdAt = CreatedAt.TryGetValue(meeting.Key, out DateTimeOffset at) ? at : DateTimeOffset.UnixEpoch,
            connections = Connections.TryGetValue(meeting.Key, out object[]? connections) ? connections.Length : 0,
        }).ToArray(),
    });

    private async Task AdmitAsync(HttpContext context)
    {
        if (Ended.ContainsKey(IdOf(context)) && !Meetings.ContainsKey(IdOf(context)))
        {
            await Problem(StatusCodes.Status404NotFound, "urn:meety:conference-not-found")(context);
            return;
        }

        string body = context.Items["body"] as string ?? string.Empty;
        if (RefuseReturns && Read(body, "returnUrl") is not null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { type = "urn:meety:invalid-admission", field = "returnUrl" });
            return;
        }

        int number = Interlocked.Increment(ref _admitted);
        string participant = ParticipantOf(Read(body, "participant") ?? "anybody");
        if (Read(body, "deliver") == "credentials")
        {
            await Credentials(participant: participant)(context);
            return;
        }

        await context.Response.WriteAsJsonAsync(new
        {
            participant,
            connection = $"c_{number}",
            expiresAt = DateTimeOffset.UnixEpoch,
            link = $"{PublicUrl}/join#{Admission}-{number}",
            credentials = (object?)null,
        });
    }

    private async Task HandleAsync(HttpContext context)
    {
        using StreamReader reader = new(context.Request.Body);
        string body = await reader.ReadToEndAsync();
        context.Items["body"] = body;
        string path = context.Request.Path.Value!;
        bool meetings = path.StartsWith("/integration/v1/meetings", StringComparison.Ordinal);
        bool question = HttpMethods.IsGet(context.Request.Method) && meetings;
        bool admission = path.EndsWith("/admissions", StringComparison.Ordinal);
        bool end = HttpMethods.IsDelete(context.Request.Method) && meetings;
        (question ? Questions : admission ? CredentialRequests : end ? Ends : Requests)
            .Enqueue($"{context.Request.Method} {context.Request.Path}{context.Request.QueryString} {context.Request.Headers.Authorization} [{body}]");
        if (question)
        {
            await (AnswerQuestion ?? (path == "/integration/v1/meetings" ? ListingAsync : StatusAsync))(context);
            return;
        }

        if (admission)
        {
            await (AnswerCredentials ?? AdmitAsync)(context);
            return;
        }

        if (end && AnswerEnd is { } answerEnd)
        {
            await answerEnd(context);
            return;
        }

        if (end)
        {
            if (!path.Contains("/connections/", StringComparison.Ordinal))
            {
                Meetings.TryRemove(IdOf(context), out _);
                Ended[IdOf(context)] = true;
            }

            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        int now = Interlocked.Increment(ref _atOnce);
        int most;
        while (now > (most = Volatile.Read(ref _mostAtOnce)))
        {
            Interlocked.CompareExchange(ref _mostAtOnce, now, most);
        }

        try
        {
            await (Answer ?? (path.StartsWith("/integration/v1/scheduled-meetings", StringComparison.Ordinal)
                ? Planned($"{PublicUrl}/conference/planned-{Interlocked.Increment(ref _created)}")
                : CreateAsync))(context);
        }
        finally
        {
            Interlocked.Decrement(ref _atOnce);
        }
    }
}
