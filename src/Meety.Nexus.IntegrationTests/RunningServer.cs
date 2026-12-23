using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What a client and an operator need.</summary>
public interface ITestServer
{
    HttpClient Client { get; }

    string SocketPath { get; }
}

/// <summary>The real server on a free port, inside the test process and with short waiting times.</summary>
public sealed class RunningServer : ITestServer, IAsyncDisposable
{
    public static readonly DatabaseOwnerTimes ShortTimes = new()
    {
        DatabaseAtStart = TimeSpan.FromSeconds(5),
        OtherInstance = TimeSpan.FromSeconds(1),
        Check = TimeSpan.FromMilliseconds(200),
        Retry = TimeSpan.FromMilliseconds(100),
        AskForResult = TimeSpan.FromSeconds(2),
    };

    /// <summary>The address under which browsers would reach the client.</summary>
    public const string Origin = "https://nexus.test";

    /// <summary>The address of Nexus Admin.</summary>
    public const string AdminOrigin = "https://admin.test";

    private static int s_ports = Random.Shared.Next(10_000);

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private RunningServer(WebApplication app, string socketPath)
    {
        _app = app;
        SocketPath = socketPath;
        _client = new HttpClient { BaseAddress = new Uri(app.Urls.First(url => !url.Contains("unix:", StringComparison.Ordinal))) };
        Admin = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = new Uri(app.Configuration["Nexus:Admin:ListenUrl"]!) };
    }

    public Changes Changes => _app.Services.GetRequiredService<Changes>();

    public DatabaseOwner Owner => _app.Services.GetRequiredService<DatabaseOwner>();

    public int ExitCode => _app.Services.GetRequiredService<ServerExit>().Code;

    public HttpClient Client => _client;

    /// <summary>At the port for Nexus Admin.</summary>
    public HttpClient Admin { get; }

    public string SocketPath { get; }

    public IServiceProvider Services => _app.Services;

    /// <summary>Starts without waiting for the database.</summary>
    public static async Task<RunningServer> StartAsync(
        string connectionString, DatabaseOwnerTimes? times = null, bool migrate = true,
        string[]? arguments = null, Action<WebApplicationBuilder>? configure = null, Action<WebApplication>? map = null)
    {
        string socketPath = Path.Combine(Path.GetTempPath(), $"nexus-{Guid.NewGuid():N}"[..18], "admin.sock");
        WebApplication app = NexusServer.Create(arguments ?? [], builder =>
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Nexus:Database:ConnectionString"] = connectionString,
                ["Nexus:Database:MigrateAtStart"] = migrate.ToString(),
                ["Nexus:PublicBaseUrl"] = Origin,
                ["Nexus:Meety:PublicUrl"] = FakeMeety.PublicUrl,
                ["Nexus:Meety:ApiUrl"] = "http://127.0.0.1:9", // Nobody answers there.
                ["Nexus:Meety:ApiKey"] = FakeMeety.Key,
                ["Nexus:Admin:SocketPath"] = socketPath,
                ["Nexus:Admin:PublicBaseUrl"] = AdminOrigin,
                ["Nexus:Admin:ListenUrl"] = $"http://127.0.0.1:{FreePort()}", // The server tells its entrances apart by the port.
                ["Nexus:Files:Folder"] = FilesFolder(connectionString),
            });
            builder.Services.AddSingleton(times ?? ShortTimes);
            configure?.Invoke(builder);
        });
        map?.Invoke(app);
        try
        {
            await app.StartAsync();
        }
        catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // It had a reason to stop before it had started completely. The test asks for the reason.
        }

        return new RunningServer(app, app.Configuration["Nexus:Admin:SocketPath"]!);
    }

    public static async Task<RunningServer> StartReadyAsync(
        string connectionString, DatabaseOwnerTimes? times = null, Action<WebApplicationBuilder>? configure = null, string[]? arguments = null)
    {
        RunningServer server = await StartAsync(connectionString, times, arguments: arguments, configure: configure);
        await server.UntilAsync(() => server.Owner.Current is not null);
        return server;
    }

    /// <summary>One file store for each database, as in an installation: servers of the same database share it.</summary>
    public static string FilesFolder(string connectionString) => Path.Combine(
        Path.GetTempPath(), "nexus-files", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(connectionString)))[..16]);

    /// <summary>Never the same twice, and below those that the system gives to others by itself.</summary>
    private static int FreePort()
    {
        while (true)
        {
            int port = 20_000 + (Interlocked.Increment(ref s_ports) % 10_000);
            using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                return port;
            }
            catch (SocketException)
            {
                // In use by somebody else.
            }
        }
    }

    /// <summary>For tests in which the server may do nothing by itself.</summary>
    public static void WithoutBackgroundWork(WebApplicationBuilder builder) => Without(builder, typeof(DeadlineTimer), typeof(CallUpkeep), typeof(MeetingWorker));

    public static void Without(WebApplicationBuilder builder, params Type[] background)
    {
        foreach (Type type in background)
        {
            builder.Services.Remove(builder.Services.Single(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType == type));
        }
    }

    public async Task<HttpStatusCode> StatusAsync(string path)
    {
        using HttpResponseMessage response = await _client.GetAsync(new Uri(path, UriKind.Relative));
        return response.StatusCode;
    }

    public Task UntilAsync(Func<bool> condition) => UntilAsync(() => Task.FromResult(condition()));

    public async Task UntilAsync(Func<Task<bool>> condition)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (!await condition())
        {
            Assert.False(limit.IsCancellationRequested, $"Did not happen in time (exit code {ExitCode}).");
            await Task.Delay(20);
        }
    }

    /// <summary>Waits until the server has stopped by itself.</summary>
    public async Task<int> UntilStoppedAsync()
    {
        await _app.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return ExitCode;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        Admin.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (Path.GetDirectoryName(SocketPath) is { } folder && Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
