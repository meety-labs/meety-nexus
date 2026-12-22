using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The server as a process of its own, as an operator runs it, so that a test can kill it.
/// It has the same address after every start.</summary>
internal sealed class ServerProcess : ITestServer, IAsyncDisposable
{
    private readonly Dictionary<string, string> _settings;
    private readonly ConcurrentQueue<string> _output = [];
    private Process? _process;

    public ServerProcess(string connectionString, FakeMeety? meety = null, params (string Name, string Value)[] settings)
    {
        using TcpListener free = new(IPAddress.Loopback, 0);
        free.Start();
        string address = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}";
        SocketPath = Path.Combine(Path.GetTempPath(), $"nexus-{Guid.NewGuid():N}"[..18], "admin.sock");
        Client = new HttpClient { BaseAddress = new Uri(address) };
        _settings = new Dictionary<string, string>
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["ASPNETCORE_URLS"] = address,
            ["Nexus__Database__ConnectionString"] = connectionString,
            ["Nexus__PublicBaseUrl"] = RunningServer.Origin,
            ["Nexus__Meety__PublicUrl"] = FakeMeety.PublicUrl,
            ["Nexus__Meety__ApiUrl"] = meety?.ApiUrl ?? "http://127.0.0.1:9", // Nobody answers there.
            ["Nexus__Meety__ApiKey"] = FakeMeety.Key,
            ["Nexus__Admin__SocketPath"] = SocketPath,
            ["Nexus__Files__Folder"] = RunningServer.FilesFolder(connectionString),
        };
        foreach ((string name, string value) in settings)
        {
            _settings[name] = value;
        }
    }

    public HttpClient Client { get; }

    public string SocketPath { get; }

    /// <summary>Does not wait until it answers.</summary>
    public void Start()
    {
        ProcessStartInfo start = new("dotnet", [Path.Combine(AppContext.BaseDirectory, "Meety.Nexus.Server.dll")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach ((string name, string value) in _settings)
        {
            start.Environment[name] = value;
        }

        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, line) => _output.Enqueue(line.Data ?? string.Empty);
        _process.ErrorDataReceived += (_, line) => _output.Enqueue(line.Data ?? string.Empty);
        Assert.True(_process.Start());
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public async Task StartReadyAsync()
    {
        Start();
        await UntilReadyAsync();
    }

    public async Task UntilReadyAsync()
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(60));
        while (true)
        {
            Assert.False(limit.IsCancellationRequested || _process!.HasExited, $"Is not ready:\n{string.Join('\n', _output)}");
            try
            {
                using HttpResponseMessage answer = await Client.GetAsync(new Uri("/health/ready", UriKind.Relative), limit.Token);
                if (answer.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                // Not listening yet.
            }

            await Task.Delay(20, CancellationToken.None);
        }
    }

    /// <summary>At once and without a farewell, as a lack of memory or a power failure would.</summary>
    public async Task KillAsync()
    {
        _process!.Kill();
        await _process.WaitForExitAsync();
        _process.Dispose();
        _process = null;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (_process is not null)
        {
            await KillAsync();
        }

        if (Path.GetDirectoryName(SocketPath) is { } folder && Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
