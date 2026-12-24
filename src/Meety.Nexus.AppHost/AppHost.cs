using System.Security.Cryptography;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.JavaScript;
using Meety.Nexus.AppHost;

// Development stack: PostgreSQL, Meety and LiveKit in containers; the Nexus server and the Vite
// dev server as native processes, so that both can be debugged. Guide: doc/development.md.
//
// Ports are fixed, because browsers use them and Meety puts its address into links. They differ
// from the ports of Meety's own stacks, so both can run at the same time.
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

MeetySettings meetySettings;
string? mediaAddress = null;
try
{
    meetySettings = MeetySettings.From(builder.Configuration.GetSection("Meety"));
    if (!meetySettings.AlreadyRunning)
    {
        mediaAddress = MediaAddress.Resolve(builder.Configuration["LiveKit:MediaAddress"]);
    }
}
catch (InvalidOperationException problem)
{
    // A setting to fix, not a crash: one line that says which and how.
    await Console.Error.WriteLineAsync($"Development stack not started: {problem.Message}").ConfigureAwait(false);
    return 1;
}

// Generated once per machine and kept in the AppHost's secret store. The data stay in a volume, so
// the password has to stay the same too.
IResourceBuilder<ParameterResource> databasePassword = Generated("database-password");
IResourceBuilder<ContainerResource> database = builder.AddContainer("database", "postgres", "18.7")
    .WithEndpoint(port: Ports.Database, targetPort: 5432, name: "tcp", isProxied: false)
    .WithEnvironment("POSTGRES_USER", "nexus")
    .WithEnvironment("POSTGRES_PASSWORD", databasePassword)
    .WithEnvironment("POSTGRES_DB", "nexus")
    .WithVolume("meety-nexus-dev-database", "/var/lib/postgresql");

IResourceBuilder<DotnetProjectResource> server = builder.AddDotnetProject("server", "../Meety.Nexus.Server/Meety.Nexus.Server.csproj")
    .WithEnvironment("Nexus__PublicBaseUrl", Ports.Url(Ports.Web))
    .WithEnvironment("Nexus__Admin__PublicBaseUrl", Ports.Url(Ports.Admin))
    .WithEnvironment("Nexus__Admin__ListenUrl", Ports.Url(Ports.AdminServer))
    .WithEnvironment("Nexus__Database__ConnectionString", ReferenceExpression.Create(
        $"Host=127.0.0.1;Port={Ports.Text(Ports.Database)};Database=nexus;Username=nexus;Password={databasePassword}"))
    .WithHttpHealthCheck("/health/ready")
    .WithUrlForEndpoint("http", url =>
    {
        url.Url = url.Url.TrimEnd('/') + "/version";
        url.DisplayText = "Server version";
    })
    .WaitFor(database);

if (meetySettings.AlreadyRunning)
{
    // For working on both: Meety runs on its own, for example from its own development stack.
    builder.AddExternalService("meety", meetySettings.ApiUrl!).WithHttpHealthCheck("/health/live");
    server
        .WithEnvironment("Nexus__Meety__ApiUrl", meetySettings.ApiUrl)
        .WithEnvironment("Nexus__Meety__PublicUrl", meetySettings.PublicUrl)
        .WithEnvironment("Nexus__Meety__ApiKey", meetySettings.ApiKey);
}
else
{
    AddMeety(mediaAddress!);
}

AddWebApplication("web", "../Meety.Nexus.Web", "Nexus", Ports.Web).WithEnvironment("NEXUS_SERVER_URL", server.GetEndpoint("http"));
AddWebApplication("admin", "../Meety.Nexus.Admin", "Nexus Admin", Ports.Admin).WithEnvironment("NEXUS_ADMIN_URL", Ports.Url(Ports.AdminServer));

await builder.Build().RunAsync().ConfigureAwait(false);
return 0;

IResourceBuilder<ViteAppResource> AddWebApplication(string name, string folder, string title, int port) =>
    builder.AddViteApp(name, folder)
        .WithEndpoint("http", endpoint =>
        {
            endpoint.Port = port;
            endpoint.TargetPort = port;
            endpoint.IsProxied = false;
        })
        .WithHttpHealthCheck("/")
        .WithUrlForEndpoint("http", url =>
        {
            url.Url = Ports.Url(port);
            url.DisplayText = title;
        })
        .WaitFor(server);

void AddMeety(string media)
{
    IResourceBuilder<ParameterResource> liveKitSecret = Generated("livekit-secret");
    IResourceBuilder<ParameterResource> integrationKey = Generated("meety-api-key");

    IResourceBuilder<ContainerResource> livekit = builder.AddContainer("livekit", "livekit/livekit-server", "v1.13.11")
        .WithHttpEndpoint(port: Ports.LiveKit, targetPort: Ports.LiveKit, name: "http", isProxied: false)
        // Browsers send sound and video straight to these ports. LiveKit tells them the numbers, so
        // they are the same inside and outside, and reachable from other devices.
        .WithContainerRuntimeArgs(
            "--publish", $"0.0.0.0:{Ports.Text(Ports.LiveKitTcp)}:{Ports.Text(Ports.LiveKitTcp)}/tcp",
            "--publish", $"0.0.0.0:{Ports.Text(Ports.LiveKitUdp)}:{Ports.Text(Ports.LiveKitUdp)}/udp")
        .WithEnvironment("LIVEKIT_CONFIG", ReferenceExpression.Create($"""
            port: {Ports.Text(Ports.LiveKit)}
            keys:
              "nexus-dev": "{liveKitSecret}"
            rtc:
              tcp_port: {Ports.Text(Ports.LiveKitTcp)}
              udp_port: {Ports.Text(Ports.LiveKitUdp)}
              use_external_ip: false
              node_ip: "{media}"
            room:
              auto_create: false
              empty_timeout: 300
              departure_timeout: 60
              max_participants: 10

            """))
        .WithHttpHealthCheck("/", endpointName: "http")
        .WithUrlForEndpoint("http", url => url.DisplayLocation = UrlDisplayLocation.DetailsOnly);

    IResourceBuilder<ContainerResource> meety = builder.AddContainer("meety", meetySettings.Image, meetySettings.Tag)
        .WithHttpEndpoint(port: Ports.Meety, targetPort: 8080, name: "http", isProxied: false)
        .WithEnvironment("Meety__PublicBaseUrl", Ports.Url(Ports.Meety))
        .WithEnvironment("Meety__LiveKit__PublicUrl", $"ws://127.0.0.1:{Ports.Text(Ports.LiveKit)}")
        .WithEnvironment("Meety__LiveKit__ApiUrl", livekit.GetEndpoint("http"))
        .WithEnvironment("Meety__LiveKit__ApiKey", "nexus-dev")
        .WithEnvironment("Meety__LiveKit__ApiSecret", liveKitSecret)
        .WithEnvironment("Meety__Integrations__0__Id", "nexus")
        .WithEnvironment("Meety__Integrations__0__Keys__0", integrationKey)
        .WithEnvironment("Meety__Integrations__0__ReturnOrigins__0", Ports.Url(Ports.Web))
        .WithEnvironment("Meety__Integration__ReferencePage", "true")
        // New at every start: links planned before a restart no longer open.
        .WithEnvironment("Meety__Scheduling__SigningSecret", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
        .WithHttpHealthCheck("/health/ready", endpointName: "http")
        .WithUrlForEndpoint("http", url => url.DisplayText = "Meety")
        .WaitFor(livekit);

    server
        .WithEnvironment("Nexus__Meety__ApiUrl", Ports.Url(Ports.Meety))
        .WithEnvironment("Nexus__Meety__PublicUrl", Ports.Url(Ports.Meety))
        .WithEnvironment("Nexus__Meety__ApiKey", integrationKey)
        .WaitFor(meety);
}

// Letters and digits only, so the value fits into connection strings and configuration files.
IResourceBuilder<ParameterResource> Generated(string name) =>
    builder.AddParameter(name, new GenerateParameterDefault { MinLength = 43, Special = false }, secret: true, persist: true);
