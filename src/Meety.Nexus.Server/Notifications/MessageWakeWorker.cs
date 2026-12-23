using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Notifications;

/// <summary>Wakes devices that are not connected for new messages from others, after <see cref="MessageNews.Delay"/>: at most
/// once per device and conversation until the conversation is read on any device or the device connects, and at most
/// <see cref="QuotaPerHour"/> times per device. Calls go through <see cref="NotificationWorker"/> and wait for nothing here.
///
/// What has been sent is kept in memory only. After a start of the server, devices count as connected at the start, so
/// nothing from before is sent again.</summary>
public sealed partial class MessageWakeWorker(
    MessageNews news, NotificationService notifications, NotificationProviders providers, DeviceConnections connections, DatabaseOwner owner,
    TimeProvider time, ILogger<MessageWakeWorker> logger) : BackgroundService
{
    public const int QuotaPerHour = 10;

    private const int MaxPerRound = 50;
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TimeToLive = TimeSpan.FromHours(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly Dictionary<(Guid Device, Guid Conversation), Sent> _sent = [];
    private readonly Dictionary<Guid, List<DateTimeOffset>> _recent = [];
    private bool _failing;

    /// <summary>What a device was woken for in a conversation.</summary>
    internal sealed record Sent(long Sequence, DateTimeOffset At);

    /// <summary>Whether to wake the device for the conversation now.</summary>
    /// <param name="wake">The newest message that counts.</param>
    /// <param name="lastConnected">See <see cref="DeviceConnections.LastConnected"/>.</param>
    /// <param name="sent">The last wake for the conversation, if any.</param>
    /// <param name="lastHour">Wakes of the device in the last hour.</param>
    /// <param name="now">Now.</param>
    internal static bool Due(MessageWake wake, DateTimeOffset lastConnected, Sent? sent, int lastHour, DateTimeOffset now) =>
        lastConnected <= now - MessageNews.Delay
        && wake.NewestAt > lastConnected
        && lastHour < QuotaPerHour
        && (sent is null || sent.At <= lastConnected || wake.ReadUpTo >= sent.Sequence);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                if (owner.Current is { } ownership)
                {
                    await LookAsync(ownership, stoppingToken).ConfigureAwait(false);
                }

                await Task.Delay(Round, time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>One round; for tests.</summary>
    internal async Task LookAsync(Ownership ownership, CancellationToken stoppingToken)
    {
#pragma warning disable CA1031 // A database that is away, or one device, must not end the worker.
        try
        {
            string[] working = providers.Working();
            if (working.Length == 0)
            {
                return;
            }

            DateTimeOffset now = time.GetUtcNow();
            Tidy(now);
            int started = 0;
            foreach (MessageWake wake in (await news.CandidatesAsync(working, stoppingToken).ConfigureAwait(false)).OrderBy(wake => wake.NewestAt))
            {
                if (started >= MaxPerRound)
                {
                    break;
                }

                var key = (wake.DeviceId, wake.ConversationId);
                List<DateTimeOffset> recent = _recent.TryGetValue(wake.DeviceId, out List<DateTimeOffset>? list) ? list : _recent[wake.DeviceId] = [];
                if (!Due(wake, connections.LastConnected(wake.DeviceId), _sent.GetValueOrDefault(key), recent.Count, now)
                    || notifications.Readable(wake.Provider, wake.Format, wake.Registration) is not { } registration
                    || providers.Find(wake.Provider) is not { } provider)
                {
                    continue;
                }

                // Counted when tried: a device that cannot be reached must not be tried every round.
                _sent[key] = new Sent(wake.Sequence, now);
                recent.Add(now);
                started++;
                await SendAsync(provider, wake, registration, ownership, stoppingToken).ConfigureAwait(false);
            }

            _failing = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!_failing)
            {
                _failing = true;
                CannotLook(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    private void Tidy(DateTimeOffset now)
    {
        foreach (var old in _sent.Where(pair => pair.Value.At < now - MessageNews.Window).Select(pair => pair.Key).ToList())
        {
            _sent.Remove(old);
        }

        foreach ((Guid device, List<DateTimeOffset> times) in _recent.ToList())
        {
            times.RemoveAll(at => at <= now - Hour);
            if (times.Count == 0)
            {
                _recent.Remove(device);
            }
        }
    }

    private async Task SendAsync(INotificationProvider provider, MessageWake wake, string registration, Ownership ownership, CancellationToken stoppingToken)
    {
#pragma warning disable CA1031 // One device must not end the round.
        try
        {
            using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, ownership.Lost);
            Delivery delivery = await provider.SendAsync(registration, TimeToLive, ending.Token).ConfigureAwait(false);
            if (delivery.Outcome == DeliveryOutcome.Gone)
            {
                await notifications.ForgetAsync(wake.BindingId, wake.Generation, ownership, ending.Token).ConfigureAwait(false);
            }
            else if (delivery.Outcome == DeliveryOutcome.Broken && providers.Break(wake.Provider))
            {
                ProviderBroken(logger, wake.Provider);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            NotSent(logger, exception, wake.Provider);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(EventId = 6004, Level = LogLevel.Warning, Message = "Cannot look for devices to wake for messages")]
    private static partial void CannotLook(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 6005, Level = LogLevel.Error, Message = "The provider of notifications {Provider} does not work until the server starts again. Check its settings.")]
    private static partial void ProviderBroken(ILogger logger, string provider);

    [LoggerMessage(EventId = 6006, Level = LogLevel.Warning, Message = "A wake for messages through {Provider} was not sent")]
    private static partial void NotSent(ILogger logger, Exception exception, string provider);
}
