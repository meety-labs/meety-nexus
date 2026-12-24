using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Which endpoints exist where, and who may use them.</summary>
public sealed class EntranceTests(PostgresServer postgres)
{
    /// <summary>The framework's answer for a path that does not exist.</summary>
    private const string Unknown = "https://tools.ietf.org/html/rfc9110#section-15.5.5";

    /// <summary>Everything that works without signing in. Adding to this list is a decision about
    /// security.</summary>
    private static readonly string[] OpenEndpoints =
    [
        "GET /version",
        "GET,HEAD /.well-known/meety-nexus",
        "POST /admin/v1/session",
        "POST /admin/v1/setup",
        "GET /api/v1/sign-in",
        "POST /api/v1/devices",
        "POST /api/v1/sign-in/email",
        "POST /api/v1/invitations/check",
        "POST /api/v1/accounts",
        "POST /integration/meety/v1/notifications", // Meety's signature instead; refused without it.
        "any /health/live",
        "any /health/ready",
    ];

    [Fact]
    public async Task Endpoints_WithoutSignIn_AreExactlyTheListedOnes()
    {
        await using RunningServer server = await StartAsync();
        RouteEndpoint[] endpoints = Endpoints(server);

        Assert.Equal(
            OpenEndpoints.Order(StringComparer.Ordinal),
            endpoints.Where(IsOpen).Select(Describe).Order(StringComparer.Ordinal));
        Assert.All(endpoints, endpoint => Assert.NotEqual(Entrance.None, endpoint.Metadata.GetMetadata<EntranceMetadata>()?.Entrance ?? Entrance.None));
    }

    [Fact]
    public async Task EveryOtherEndpoint_RefusesWithoutItsOwnSignIn_AndExistsOnlyAtItsEntrances()
    {
        await using RunningServer server = await StartAsync();
        using HttpClient local = server.LocalClient();
        string device = await server.SignInAsync("alice");
        AdminPage administrator = await AdminPage.SignInAsync(server);
        RouteEndpoint[] closed = [.. Endpoints(server).Where(endpoint => !IsOpen(endpoint))];
        Assert.NotEmpty(closed);

        foreach (RouteEndpoint endpoint in closed)
        {
            HttpMethod method = new(endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods[0]);
            string path = Path(endpoint);
            Entrance where = endpoint.Metadata.GetRequiredMetadata<EntranceMetadata>().Entrance;
            Assert.Equal(path.StartsWith("/admin/", StringComparison.Ordinal), !where.HasFlag(Entrance.Client));

            // At the client entrance. The cookie of an administrator means nothing there.
            foreach ((string? token, string? cookie) in ((string?, string?)[])[(null, null), ("wrong", null), (new string('A', 43), null), (null, administrator.Cookie)])
            {
                Accounts.Answer answer = await server.SendAsync(method, path, token: token, cookie: cookie, origin: RunningServer.Origin);
                Expect(where.HasFlag(Entrance.Client), answer);
                Assert.True(answer.Headers.CacheControl?.NoStore);
            }

            // At the entrance for Nexus Admin. A device means nothing there, whatever address the request claims.
            foreach ((string? token, string? cookie) in ((string?, string?)[])[(null, null), (device, null), (null, $"__Host-nexus-device={device}"), (null, $"__Host-nexus-admin={device}")])
            {
                Expect(where.HasFlag(Entrance.Admin), await server.SendAsync(method, path, token: token, cookie: cookie, origin: RunningServer.AdminOrigin, through: server.Admin));
            }

            if (!where.HasFlag(Entrance.Local))
            {
                Expect(false, await server.SendAsync(method, path, token: device, cookie: administrator.Cookie, through: local));
            }
        }

        static void Expect(bool exists, Accounts.Answer answer) =>
            Assert.Equal(exists ? (HttpStatusCode.Unauthorized, Problems.SignInRequired) : (HttpStatusCode.NotFound, Unknown), (answer.Status, answer.Type));
    }

    /// <summary>Usual libraries for event streams ask for nothing but a stream. Without the type, a program cannot
    /// know whether Nexus has signed it out or a proxy refuses it, and would throw away its token.</summary>
    [Theory]
    [InlineData("text/event-stream")]
    [InlineData("text/html")]
    [InlineData("application/json, text/event-stream")]
    [InlineData("*/*")]
    public async Task Refusal_SaysItsType_WhateverTheRequestAccepts(string accept)
    {
        await using RunningServer server = await StartAsync();
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/v1/events", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Accept", accept);
        using HttpResponseMessage answer = await server.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode.Unauthorized, "application/problem+json"), (answer.StatusCode, answer.Content.Headers.ContentType?.MediaType));
        JsonElement problem = await answer.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(
            (Problems.SignInRequired, "Sign in first.", 401),
            (problem.GetProperty("type").GetString(), problem.GetProperty("title").GetString(), problem.GetProperty("status").GetInt32()));
        Assert.NotEmpty(problem.GetProperty("traceId").GetString()!);
    }

    [Fact]
    public async Task WhereAConnectionCameIn_CannotBeClaimed()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server);
        Uri client = server.Client.BaseAddress!;
        Uri admin = server.Admin.BaseAddress!;
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(client, "/admin/v1/session"));
        request.Headers.Host = admin.Authority;
        request.Headers.Add("X-Forwarded-Host", "admin.test");
        request.Headers.Add("X-Forwarded-Port", $"{admin.Port}");
        request.Headers.Add("Cookie", page.Cookie);
        Assert.Equal(HttpStatusCode.NotFound, (await server.Client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await page.GetAsync("session")).Status);
    }

    [Fact]
    public async Task Endpoint_WithoutARule_DoesNotExist()
    {
        await using RunningServer server = await StartAsync(app =>
        {
            app.MapGet("/test/no-rule", () => "secret");
            app.MapGet("/test/no-entrance", () => "secret").AllowAnonymous();
            app.MapGet("/test/nobody-named", () => "secret").At(Entrance.Client);
            app.MapGet("/test/complete", () => "open").At(Entrance.Client).AllowAnonymous();
        });

        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync("/test/no-rule"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync("/test/no-entrance"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync("/test/nobody-named"));
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync("/test/complete"));
    }

    [Fact]
    public async Task EveryAnswer_ForbidsStoring_AlsoErrors()
    {
        await using RunningServer server = await StartAsync(app =>
            app.MapGet("/test/crash", string () => throw new InvalidOperationException("secret")).At(Entrance.Client).AllowAnonymous());
        string token = await server.SignInAsync("alice");
        (HttpStatusCode Expected, HttpMethod Method, string Path, object? Content)[] requests =
        [
            (HttpStatusCode.OK, HttpMethod.Get, "/api/v1/me", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/api/v1/users?search=bob", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/health/live", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/health/ready", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/version", null),
            (HttpStatusCode.BadRequest, HttpMethod.Get, "/api/v1/users", null),
            (HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/devices", new StringContent("{", Encoding.UTF8, "application/json")),
            (HttpStatusCode.UnsupportedMediaType, HttpMethod.Post, "/api/v1/devices", new StringContent("code=x", Encoding.UTF8, "text/plain")),
            (HttpStatusCode.RequestEntityTooLarge, HttpMethod.Post, "/api/v1/devices", new { code = new string('x', 20_000) }),
            (HttpStatusCode.MethodNotAllowed, HttpMethod.Delete, "/api/v1/me", null),
            (HttpStatusCode.NotFound, HttpMethod.Get, "/api/v1/nothing", null),
            (HttpStatusCode.NotFound, HttpMethod.Delete, "/admin/v1/users", null),
            (HttpStatusCode.NotFound, HttpMethod.Post, "/admin/v1/users", new StringContent("x", Encoding.UTF8, "text/plain")),
            (HttpStatusCode.InternalServerError, HttpMethod.Get, "/test/crash", null),
        ];

        foreach ((HttpStatusCode expected, HttpMethod method, string path, object? content) in requests)
        {
            Accounts.Answer answer = await server.SendAsync(method, path, content, token);
            Assert.True(expected == answer.Status, $"{method} {path}: {answer.Status}");
            Assert.True(answer.Headers.CacheControl?.NoStore, $"{method} {path} may be stored.");
            Assert.DoesNotContain("secret", answer.Body.ToString(), StringComparison.Ordinal);
        }
    }

    private static string Path(RouteEndpoint endpoint)
    {
        string path = endpoint.RoutePattern.RawText!.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{deviceId:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{user:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{message:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{root:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{attachment:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{version}", "0123456789abcdef", StringComparison.Ordinal)
            .Replace("{provider}", "web-push", StringComparison.Ordinal);
        Assert.DoesNotContain('{', path);
        return path;
    }

    private static bool IsOpen(Endpoint endpoint) => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    private static RouteEndpoint[] Endpoints(RunningServer server) =>
        [.. server.Services.GetRequiredService<EndpointDataSource>().Endpoints.Cast<RouteEndpoint>()];

    private static string Describe(RouteEndpoint endpoint) =>
        $"{string.Join(',', endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["any"])} {endpoint.RoutePattern.RawText}";

    private async Task<RunningServer> StartAsync(Action<WebApplication>? map = null)
    {
        RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), map: map);
        await server.UntilAsync(() => server.Owner.Current is not null);
        return server;
    }
}
