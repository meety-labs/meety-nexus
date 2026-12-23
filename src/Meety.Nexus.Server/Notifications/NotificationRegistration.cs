using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Notifications;

public static class NotificationRegistration
{
    /// <summary>A provider that is switched on is one more <see cref="INotificationProvider"/> here.</summary>
    public static void AddNotifications(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<WebPushOptions>, WebPushOptionsValidator>();
        services.AddOptions<WebPushOptions>().Bind(configuration.GetSection(WebPushOptions.SectionName));
        if (configuration.GetValue<bool>($"{WebPushOptions.SectionName}:{nameof(WebPushOptions.Enabled)}"))
        {
            services.AddSingleton<INotificationProvider, WebPushProvider>();
        }

        services.AddSingleton<NotificationProviders>();
        services.AddSingleton<NotificationService>();
        services.AddSingleton<NotificationWakeUp>();
        services.AddSingleton<INotifier>(provider => provider.GetRequiredService<NotificationWakeUp>());
        services.AddHostedService<NotificationWorker>();
        services.AddSingleton<MessageNews>();
        services.AddHostedService<MessageWakeWorker>();
    }
}
