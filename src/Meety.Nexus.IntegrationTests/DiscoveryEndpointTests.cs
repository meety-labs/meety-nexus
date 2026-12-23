using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Discovery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What a client asks before anything else, at every entrance of clients, and only there.</summary>
public sealed class DiscoveryEndpointTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Document_IsOpenToEveryone_AndMayBeKeptForFiveMinutes()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder =>
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Nexus:Discovery:InstallationName"] = "Example",
                ["Nexus:Discovery:Desktop:Recommended"] = "0.3.1",
                ["Nexus:Discovery:Desktop:Downloads:0:Platform"] = "windows-x64",
                ["Nexus:Discovery:Desktop:Downloads:0:Kind"] = "installer",
                ["Nexus:Discovery:Desktop:Downloads:0:Url"] = "https://mirror.example.com/setup.exe",
            }));

        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(DiscoveryDocument.Path, UriKind.Relative));
        request.Headers.Add("Origin", "https://elsewhere.example.com");
        using HttpResponseMessage answer = await server.Client.SendAsync(request, Cancelled);
        Assert.Equal((HttpStatusCode.OK, "application/json"), (answer.StatusCode, answer.Content.Headers.ContentType?.MediaType));
        Assert.Equal((true, TimeSpan.FromMinutes(5)), (answer.Headers.CacheControl?.Public ?? false, answer.Headers.CacheControl?.MaxAge));
        Assert.Equal("*", answer.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(answer.Headers.Contains("Access-Control-Allow-Credentials"));

        using JsonDocument body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Cancelled));
        JsonElement root = body.RootElement;
        Assert.Equal((1, "meety-nexus", "Example", ClientContract.Current), (
            root.GetProperty("format").GetInt32(), root.GetProperty("product").GetString(),
            root.GetProperty("installation").GetProperty("name").GetString(),
            root.GetProperty("apis").GetProperty("client").GetProperty("contract").GetString()));
        JsonElement desktop = root.GetProperty("clients").GetProperty("desktop");
        Assert.Equal(("0.3.1", "https://mirror.example.com/setup.exe"), (desktop.GetProperty("recommended").GetString(), desktop.GetProperty("downloads")[0].GetProperty("url").GetString()));
        Assert.Equal($"{RunningServer.Origin}/", root.GetProperty("clients").GetProperty("web").GetProperty("url").GetString());

        // The same again costs nothing.
        EntityTagHeaderValue tag = answer.Headers.ETag!;
        using HttpRequestMessage again = new(HttpMethod.Get, new Uri(DiscoveryDocument.Path, UriKind.Relative));
        again.Headers.IfNoneMatch.Add(tag);
        Assert.Equal(HttpStatusCode.NotModified, (await server.Client.SendAsync(again, Cancelled)).StatusCode);

        using HttpRequestMessage head = new(HttpMethod.Head, new Uri(DiscoveryDocument.Path, UriKind.Relative));
        using HttpResponseMessage headAnswer = await server.Client.SendAsync(head, Cancelled);
        Assert.Equal((HttpStatusCode.OK, 0), (headAnswer.StatusCode, (await headAnswer.Content.ReadAsByteArrayAsync(Cancelled)).Length));

        using HttpClient local = server.LocalClient();
        Assert.Equal(HttpStatusCode.OK, (await local.GetAsync(new Uri($"http://localhost{DiscoveryDocument.Path}"), Cancelled)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.Admin.GetAsync(new Uri(DiscoveryDocument.Path, UriKind.Relative), Cancelled)).StatusCode);
    }

    [Fact]
    public async Task WrongSettings_AreRefused()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder =>
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Nexus:Discovery:Desktop:Downloads:0:Platform"] = "linux-x64",
                ["Nexus:Discovery:Desktop:Downloads:0:Kind"] = "deb",
                ["Nexus:Discovery:Desktop:Downloads:0:Url"] = "http://mirror.example.com/a.deb",
            }));

        OptionsValidationException refused = Assert.Throws<OptionsValidationException>(() => server.Services.GetRequiredService<IOptions<DiscoveryOptions>>().Value);
        Assert.Contains("Nexus:Discovery:Desktop:Downloads:0:Url", refused.Message, StringComparison.Ordinal);
    }
}
