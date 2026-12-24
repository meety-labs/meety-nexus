using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Three people with one device each, on a server whose clock the test sets forward.</summary>
internal sealed record Scene(string Connection, RunningServer Server, AdjustableClock Clock, Device Alice, Device Bob, Device Carol) : IAsyncDisposable
{
    public static async Task<Scene> CreateAsync(string connection, Action<WebApplicationBuilder>? configure = null, string[]? arguments = null)
    {
        AdjustableClock clock = new();
        RunningServer server = await RunningServer.StartReadyAsync(connection, configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            configure?.Invoke(builder);
        }, arguments: arguments);
        return new Scene(
            connection, server, clock,
            await SignInAsync(server, "alice", "Alice Ahl"), await SignInAsync(server, "bob", "Bob Berg"), await SignInAsync(server, "carol", "Carol Dahl"));
    }

    public Task<Device> SignInAsync(string login) => SignInAsync(Server, login, login);

    public async Task<Device> SecondDeviceAsync(string login, Device first) =>
        new(Server, (await Server.EnrolAsync(await Server.CreateCodeAsync(login), "Phone")).Body.GetProperty("token").GetString()!, first.User);

    public Task<string> StoredStateAsync(Guid call) => PostgresServer.ReadAsync<string>(Connection, $"SELECT state FROM calls WHERE id = '{call}'");

    public Task<long> CountAsync(string table) => PostgresServer.ReadAsync<long>(Connection, $"SELECT count(*) FROM {table}");

    /// <summary>For tests without the worker that creates meetings.</summary>
    public async Task MakeReadyAsync(Guid call) => Assert.Equal(1, await PostgresServer.ExecuteAsync(
        Connection, $"UPDATE calls SET state = 'ready', meeting_occurrence = NULL, version = version + 1, deadline = deadline + interval '2 hours' WHERE id = '{call}' AND state = 'provisioning'"));

    /// <summary>Until so many requests wait for a lock in the database.</summary>
    public async Task UntilSomebodyWaitsAsync(int requests = 1)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await PostgresServer.ReadAsync<long>(
            Connection, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < requests)
        {
            await Task.Delay(20, limit.Token);
        }
    }

    public ValueTask DisposeAsync() => Server.DisposeAsync();

    public static async Task<Device> SignInAsync(ITestServer server, string login, string name)
    {
        string token = await server.SignInAsync(login, name);
        return new Device(server, token, (await server.SendAsync(HttpMethod.Get, "/api/v1/me", token: token)).Body.GetProperty("user").GetProperty("id").GetGuid());
    }
}

/// <summary>What a client does, as short calls.</summary>
internal sealed record Device(ITestServer Server, string Token, Guid User)
{
    public Task<Accounts.Answer> GetAsync(string path) => Server.SendAsync(HttpMethod.Get, path, token: Token);

    public Task<Accounts.Answer> PostAsync(string path, object? content = null) => Server.SendAsync(HttpMethod.Post, path, content, Token);

    public Task<Accounts.Answer> PutAsync(string path, object? content = null) => Server.SendAsync(HttpMethod.Put, path, content, Token);

    public Task<Accounts.Answer> PatchAsync(string path, object content) => Server.SendAsync(HttpMethod.Patch, path, content, Token);

    public Task<Accounts.Answer> DeleteAsync(string path) => Server.SendAsync(HttpMethod.Delete, path, token: Token);

    /// <summary>A file for a message of the conversation; <paramref name="chunked"/> sends it without a length.</summary>
    public Task<Accounts.Answer> UploadAsync(Guid conversation, string name, byte[] bytes, string type = "application/octet-stream", bool chunked = false)
    {
        HttpContent content = chunked ? new WithoutLength(bytes) : new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return Server.SendAsync(HttpMethod.Post, $"/api/v1/conversations/{conversation}/attachments?name={Uri.EscapeDataString(name)}", content, Token);
    }

    public Task<Accounts.Answer> CallAsync(Device other, string type = "audio", Guid? request = null, Guid? endCall = null) =>
        PostAsync("/api/v1/calls", new { requestId = request ?? Guid.NewGuid(), userId = other.User, type, endCall });

    public Task<Accounts.Answer> ActAsync(Guid call, string action) => PostAsync($"/api/v1/calls/{call}/{action}");

    public async Task<JsonElement> SituationAsync()
    {
        Accounts.Answer answer = await GetAsync("/api/v1/calls/current");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Body;
    }

    /// <summary>The situation without the seconds that are left, to compare it at two moments.</summary>
    public async Task<string> TimelessSituationAsync()
    {
        JsonNode situation = JsonNode.Parse((await SituationAsync()).GetRawText())!;
        (situation["current"] as JsonObject)?.Remove("secondsLeft");
        return situation.ToJsonString();
    }

    public async Task<long> RevisionAsync() => (await SituationAsync()).GetProperty("revision").GetInt64();

    public async Task<string?> StateAsync() =>
        (await SituationAsync()).GetProperty("current") is { ValueKind: JsonValueKind.Object } call ? call.GetProperty("state").GetString() : null;

    public async Task<string?> StateAsync(Guid call) =>
        (await GetAsync($"/api/v1/calls/{call}")).Body.GetProperty("call").GetProperty("state").GetString();

    public Task<Listener> ListenAsync(Guid? stream = null) => Listener.OpenAsync(Server, Token, stream);
}

/// <summary>One open event stream.</summary>
internal sealed class Listener : IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;

    private Listener(HttpResponseMessage response, StreamReader reader)
    {
        _response = response;
        _reader = reader;
    }

    public HttpResponseMessage Response => _response;

    /// <summary>Returns after <c>sync</c>.</summary>
    public static async Task<Listener> OpenAsync(ITestServer server, string token, Guid? stream = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"/api/v1/events{(stream is null ? null : $"?stream={stream}")}", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response = await server.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Listener listener = new(response, new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken)));
        Assert.Equal("sync {}", await listener.NextAsync(heartbeats: true));
        return listener;
    }

    /// <returns>Name and data of the next event, or <c>null</c> when the stream has ended.</returns>
    public async Task<string?> NextAsync(bool heartbeats = false)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (true)
        {
            try
            {
                string? name = await _reader.ReadLineAsync(limit.Token);
                string? data = await _reader.ReadLineAsync(limit.Token);
                string? end = await _reader.ReadLineAsync(limit.Token);
                if (name is null || data is null || end is null)
                {
                    return null;
                }

                string text = $"{name.Replace("event: ", string.Empty, StringComparison.Ordinal)} {data.Replace("data: ", string.Empty, StringComparison.Ordinal)}";
                if (heartbeats || text != "heartbeat {}")
                {
                    return text;
                }
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>Reads until the wanted revision; several changes can be one event, and others can come in between.</summary>
    public async Task UntilRevisionAsync(long revision)
    {
        string? text;
        do
        {
            text = await NextAsync();
            Assert.NotNull(text);
        }
        while (!text.StartsWith("call ", StringComparison.Ordinal) || long.Parse(text[("call {\"revision\":".Length)..^1], CultureInfo.InvariantCulture) < revision);
    }

    public ValueTask DisposeAsync()
    {
        _reader.Dispose();
        _response.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A body whose length is not known in advance, as a stream sends it.</summary>
internal sealed class WithoutLength(byte[] bytes) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes, CancellationToken.None).AsTask();

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}
