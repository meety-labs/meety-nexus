using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Files;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Messaging;

public static class MessagingRegistration
{
    /// <summary>Conversations, their messages and files. The typing notices come from the events.</summary>
    public static void AddMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MessagingOptions>().Bind(configuration.GetSection(MessagingOptions.SectionName)).ValidateDataAnnotations();
        services.AddSingleton<ConversationAccess>();
        services.AddSingleton<Conversations>();
        services.AddSingleton<ConversationMessages>();

        services.AddOptions<AttachmentOptions>().Bind(configuration.GetSection(AttachmentOptions.SectionName)).ValidateDataAnnotations();
        services.AddFileStore(configuration);
        services.AddSingleton<IAttachmentPolicy, AcceptAllAttachments>();
        services.AddSingleton<IUploadTransform, KeepAsUploaded>();
        services.AddSingleton<AttachmentStore>();
        services.AddSingleton<FileStates>();
        services.AddSingleton<Attachments>();
        services.AddSingleton<FileChecks>();
        services.AddHostedService<AttachmentHousekeeping>();
        services.AddHealthChecks().AddCheck<AttachmentStoreHealthCheck>("files", tags: [DiagnosticsEndpoints.ReadyTag]);
    }

    /// <summary>Reads the settings, so that wrong ones stop the server at its start.</summary>
    public static void CheckMessagingSettings(this IServiceProvider services)
    {
        _ = services.GetRequiredService<IOptions<MessagingOptions>>().Value;
        _ = services.GetRequiredService<IOptions<AttachmentOptions>>().Value;
        _ = services.GetRequiredService<IOptions<FileStoreOptions>>().Value;
    }
}
