using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.AdminApi;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.ClientApi;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Discovery;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Notifications;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Builds and runs the server and its commands.</summary>
public static partial class NexusServer
{
    private const string MigrateCommand = "migrate";

    /// <summary>More than any request of the API needs.</summary>
    private const int MaxRequestBytes = 16 * 1024;

    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? command = args.FirstOrDefault();
        if (command == HealthProbe.Argument)
        {
            return await HealthProbe.RunAsync().ConfigureAwait(false);
        }

        // A word that is no command must not start a server.
        bool migrate = command == MigrateCommand;
        if (command is not null && !migrate && !command.StartsWith('-'))
        {
            ConfigurationManager settings = WebApplication.CreateBuilder([]).Configuration;
            string socketPath = (settings.GetSection(AdminOptions.SectionName).Get<AdminOptions>() ?? new AdminOptions()).SocketPath;
            return await CommandLine.RunAsync(args, socketPath, Console.Out, Console.Error).ConfigureAwait(false);
        }

        WebApplication app = Create(migrate ? args[1..] : args);
        ComponentIdentity identity = ComponentIdentity.Current;
        await using (app.ConfigureAwait(false))
        {
            Starting(app.Logger, identity);
            try
            {
                _ = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
                if (!migrate)
                {
                    _ = app.Services.GetRequiredService<IOptions<NexusOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<AdminOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<ProxyOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<AccountOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<DeviceOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<AuditOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<CallOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<MeetyOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<MeetingOptions>>().Value;
                    app.Services.CheckMessagingSettings();
                    _ = app.Services.GetRequiredService<IOptions<MailOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<EmailOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<PictureOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<WebPushOptions>>().Value;
                    _ = app.Services.GetRequiredService<IOptions<DiscoveryOptions>>().Value;
                }
            }
            catch (OptionsValidationException refused)
            {
                string failures = string.Join(" ", refused.Failures);
                SettingsRefused(app.Logger, failures);
                return ExitCodes.SettingsRefused;
            }

            if (migrate)
            {
                return await app.Services.GetRequiredService<DatabaseOwner>().MigrateAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return await RunAsync(app).ConfigureAwait(false);
        }
    }

    /// <returns>The exit code, also if the server has to stop before it has started completely.</returns>
    internal static async Task<int> RunAsync(WebApplication app)
    {
        // Running disposes the services.
        ServerExit exit = app.Services.GetRequiredService<ServerExit>();
        CancellationToken stopping = app.Lifetime.ApplicationStopping;
        try
        {
            await app.RunAsync().ConfigureAwait(false);
        }
        catch (LocalSocketException refused)
        {
            SocketRefused(app.Logger, refused.Message);
            return refused.ExitCode;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The start was cut off. That is no failure of its own.
        }

        return exit.Code;
    }

    /// <summary>Builds the server; tests replace settings and services with <paramref name="configure"/>.</summary>
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
        builder.Services.AddOptions<DatabaseOptions>().Bind(builder.Configuration.GetSection(DatabaseOptions.SectionName));
        builder.Services.AddSingleton<IValidateOptions<NexusOptions>, NexusOptionsValidator>();
        builder.Services.AddOptions<NexusOptions>().Bind(builder.Configuration.GetSection(NexusOptions.SectionName));
        builder.Services.AddSingleton<IValidateOptions<AdminOptions>, AdminOptionsValidator>();
        builder.Services.AddOptions<AdminOptions>().Bind(builder.Configuration.GetSection(AdminOptions.SectionName));
        builder.Services.AddSingleton<IValidateOptions<ProxyOptions>, ProxyOptionsValidator>();
        builder.Services.AddOptions<ProxyOptions>().Bind(builder.Configuration.GetSection(ProxyOptions.SectionName));
        builder.Services.AddOptions<AccountOptions>().Bind(builder.Configuration.GetSection(AccountOptions.SectionName)).ValidateDataAnnotations();
        builder.Services.AddOptions<AuditOptions>().Bind(builder.Configuration.GetSection(AuditOptions.SectionName)).ValidateDataAnnotations();
        builder.Services.AddOptions<DeviceOptions>().Bind(builder.Configuration.GetSection(DeviceOptions.SectionName)).ValidateDataAnnotations();
        builder.Services.AddOptions<CallOptions>().Bind(builder.Configuration.GetSection(CallOptions.SectionName)).ValidateDataAnnotations();
        builder.Services.AddSingleton<IValidateOptions<MeetyOptions>, MeetyOptionsValidator>();
        builder.Services.AddOptions<MeetyOptions>().Bind(builder.Configuration.GetSection(MeetyOptions.SectionName));
        builder.Services.AddOptions<MeetingOptions>().Bind(builder.Configuration.GetSection(MeetingOptions.SectionName)).ValidateDataAnnotations();
        builder.Services.AddSingleton<IValidateOptions<MailOptions>, MailOptionsValidator>();
        builder.Services.AddOptions<MailOptions>().Bind(builder.Configuration.GetSection(MailOptions.SectionName));
        builder.Services.AddOptions<EmailOptions>().Bind(builder.Configuration.GetSection(EmailOptions.SectionName)).ValidateDataAnnotations()
            .Validate<IOptions<MailOptions>>((email, mail) => !email.SignIn || mail.Value.IsOn, $"{EmailOptions.SectionName}:{nameof(EmailOptions.SignIn)} needs {MailOptions.SectionName}.");
        builder.Services.AddOptions<PictureOptions>().Bind(builder.Configuration.GetSection(PictureOptions.SectionName));
        builder.Services.AddDiscovery(builder.Configuration);
        builder.Services.AddSingleton<PublicAddress>();
        builder.Services.AddSingleton<AdminAddress>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ServerExit>();
        builder.Services.AddHostedService<LocalSocket>();
        builder.Services.AddProblems();
        builder.AddNexusTelemetry();

        // First: hosted services stop in reverse order, so ownership is given up last.
        builder.Services.AddNexusStorage();
        builder.Services.AddHealthChecks().AddCheck<OwnershipHealthCheck>("database", tags: [DiagnosticsEndpoints.ReadyTag]);
        builder.Services.AddSingleton<SmtpDelivery>();
        builder.Services.AddSingleton<Mailer>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<Mailer>());
        builder.Services.AddSingleton<EmailMessages>();
        builder.Services.AddSingleton<EmailLimits>();
        builder.Services.AddSingleton<InvitationLimits>();
        builder.Services.AddSingleton<EmailService>();
        builder.Services.AddSingleton<EmailSignIn>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<EmailSignIn>());
        builder.Services.AddSingleton<PictureService>();
        builder.Services.AddSingleton(provider => new GravatarClient(provider.GetRequiredService<IOptions<PictureOptions>>(), provider.GetRequiredService<ILogger<GravatarClient>>()));
        builder.Services.AddSingleton(new PresenceTimes());
        builder.Services.AddSingleton<PresenceService>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<PresenceService>());
        builder.Services.AddSingleton<AccountService>();
        builder.Services.AddSingleton<DeviceService>();
        builder.Services.AddSingleton<DirectoryService>();
        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton(new EventTimes());
        builder.Services.AddSingleton<DeviceConnections>();
        builder.Services.AddSingleton<Subscriptions>();
        builder.Services.AddSingleton<INotifier>(provider => provider.GetRequiredService<Subscriptions>());
        builder.Services.AddSingleton<ITypingNotices>(provider => provider.GetRequiredService<Subscriptions>());
        builder.Services.AddSingleton<CallService>();
        builder.Services.AddSingleton<UserAdministration>();
        builder.Services.AddSingleton<Invitations>();
        builder.Services.AddSingleton<InstallationDefaults>();
        builder.Services.AddMessaging(builder.Configuration);
        builder.Services.AddSingleton<Administrators>();
        builder.Services.AddSingleton<AdminSessions>();
        builder.Services.AddSingleton<AuditTrail>();
        builder.Services.AddSingleton<Recovery>();
        builder.Services.AddSingleton<FileMaintenance>();
        builder.Services.AddSingleton<AdminJobs>();
        builder.Services.AddSingleton<Dashboard>();
        builder.Services.AddHostedService<Housekeeping>();
        builder.Services.AddHostedService<DeadlineTimer>();
        builder.Services.AddHostedService<CallUpkeep>();
        builder.Services.AddSingleton<DeviceContacts>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<DeviceContacts>());
        builder.Services.AddAuthentication(DeviceSignIn.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, DeviceSignIn>(DeviceSignIn.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, LocalOperatorSignIn>(LocalOperatorSignIn.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, AdministratorSignIn>(AdministratorSignIn.SchemeName, null);
        builder.Services.AddClientApiDescription();
        builder.Services.AddAdminApiDescription();
        builder.Services.AddProtectionKeys(); // After the sign-in, which adds the framework's data protection too.
        builder.Services.AddMeetings();
        builder.Services.AddNotifications(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddRequestLimits();
        builder.Services.AddClientLimits();
        builder.Services.AddAdminLimits();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = MaxRequestBytes);
        configure?.Invoke(builder);
        builder.AddEntrances();

        WebApplication app = builder.Build();
        app.UseResponseHeaders();
        app.UseTrustedProxies();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseEntrances();
        app.UsePages();
        app.UseOriginCheck();
        app.UseAdminOriginCheck();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseClientHeader();
        app.MapDiagnosticsEndpoints();
        app.MapDiscoveryEndpoints();
        app.MapClientApi();
        app.MapMeetyNotifications();
        app.MapAdminEndpoints();
        return app;
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Starting {Identity}")]
    private static partial void Starting(ILogger logger, ComponentIdentity identity);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Critical, Message = "Settings refused: {Failures}")]
    private static partial void SettingsRefused(ILogger logger, string failures);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Critical, Message = "The socket for commands cannot be used: {Problem}")]
    private static partial void SocketRefused(ILogger logger, string problem);
}
