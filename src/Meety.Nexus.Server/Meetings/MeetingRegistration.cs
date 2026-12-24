using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Meetings;

public static class MeetingRegistration
{
    public static void AddMeetings(this IServiceCollection services)
    {
        services.AddSingleton<MeetyClient>();
        services.AddSingleton<MeetingJoining>();
        services.AddSingleton<MeetingWakeUp>();
        services.AddSingleton<INotifier>(provider => provider.GetRequiredService<MeetingWakeUp>());
        services.AddHostedService<MeetingWorker>();
        services.AddSingleton(new WatchTimes());
        services.AddSingleton<MeetingReadings>();
        services.AddHostedService<MeetingWatcher>();
        services.AddSingleton<MeetyNotifications>();
        services.AddSingleton(new CleanupTimes());
        services.AddHostedService<MeetingCleanup>();
        services.AddSingleton<MeetingEndWakeUp>();
        services.AddSingleton<INotifier>(provider => provider.GetRequiredService<MeetingEndWakeUp>());
        services.AddSingleton(new MeetingEndTimes());
        services.AddHostedService<MeetingEnder>();
    }
}
