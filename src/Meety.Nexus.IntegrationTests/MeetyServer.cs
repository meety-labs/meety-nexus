using System.Diagnostics;
using System.Globalization;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The real Meety with a real LiveKit. Uses the server named by
/// NEXUS_IT_MEETY (CI service), otherwise starts the pinned images with Docker. NEXUS_IT_MEETY_IMAGE names
/// another image of Meety, to try a version before its release.</summary>
public sealed class MeetyServer : IAsyncLifetime
{
    /// <summary>Keep both equal to the CI services and the development stack.</summary>
    public const string MeetyImage = "registry.digixoil.se/meety:feature-meeting-sync";
    public const string LiveKitImage = "livekit/livekit-server:v1.13.11";

    // The same values as in CI. They are of use only for these tests.
    public const string PublicUrl = "https://meet.example.test";
    public const string MediaUrl = "wss://rtc.example.test";
    private const string Key = "it-integration-key-0123456789-0123456789";
    private const string LiveKitKey = "it-key";
    private const string LiveKitSecret = "it-secret-0123456789-0123456789-0123456";
    private const ushort MeetyPort = 8080;

    private readonly List<IAsyncDisposable> _started = [];

    public Uri Address { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        string? external = Environment.GetEnvironmentVariable("NEXUS_IT_MEETY");
        Address = string.IsNullOrWhiteSpace(external) ? await StartAsync() : new Uri(external);
        using HttpClient client = new() { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(5) };
        long started = Stopwatch.GetTimestamp();
        while (await ProblemAsync(client) is { } problem)
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromMinutes(2), $"Meety at {Address} is not ready: {problem}");
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
    }

    public void Configure(WebApplicationBuilder nexus, string key = Key) => nexus.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Nexus:Meety:ApiUrl"] = Address.ToString(),
        ["Nexus:Meety:PublicUrl"] = PublicUrl,
        ["Nexus:Meety:ApiKey"] = key,
    });

    public async ValueTask DisposeAsync()
    {
        foreach (IAsyncDisposable started in _started.AsEnumerable().Reverse())
        {
            await started.DisposeAsync();
        }
    }

    /// <returns><c>null</c> when Meety is ready.</returns>
    private static async Task<string?> ProblemAsync(HttpClient client)
    {
        try
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), CancellationToken.None);
            return response.IsSuccessStatusCode ? null : $"status {(int)response.StatusCode}";
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return exception.Message;
        }
    }

    private async Task<Uri> StartAsync()
    {
        INetwork network = new NetworkBuilder().Build();
        _started.Add(network);
        await network.CreateAsync();
        IContainer liveKit = new ContainerBuilder(LiveKitImage)
            .WithNetwork(network).WithNetworkAliases("livekit")
            .WithEnvironment("LIVEKIT_CONFIG", $"""
                port: 7880
                keys:
                  "{LiveKitKey}": "{LiveKitSecret}"
                room:
                  auto_create: false
                """)
            .Build();
        IContainer meety = new ContainerBuilder(Environment.GetEnvironmentVariable("NEXUS_IT_MEETY_IMAGE") is { Length: > 0 } image ? image : MeetyImage)
            .WithNetwork(network).WithPortBinding(MeetyPort, assignRandomHostPort: true)
            .WithEnvironment(new Dictionary<string, string>
            {
                ["Meety__PublicBaseUrl"] = PublicUrl,
                ["Meety__LiveKit__PublicUrl"] = MediaUrl,
                ["Meety__LiveKit__ApiUrl"] = "http://livekit:7880",
                ["Meety__LiveKit__ApiKey"] = LiveKitKey,
                ["Meety__LiveKit__ApiSecret"] = LiveKitSecret,
                ["Meety__Integrations__0__Id"] = "nexus",
                ["Meety__Integrations__0__Keys__0"] = Key,
                ["Meety__Scheduling__SigningSecret"] = "TPb9gQcNwqQ6bmXmAwQFbVyY4dQ144gk3/Azqt62W6k=",
            })
            .Build();
        foreach (IContainer container in (IContainer[])[liveKit, meety])
        {
            _started.Add(container);
            await container.StartAsync();
        }

        return new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{meety.Hostname}:{meety.GetMappedPublicPort(MeetyPort)}"));
    }
}
