using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Meety.Nexus.Server.Diagnostics;

namespace Meety.Nexus.Server.Events;

/// <summary>One open event stream of a device. It keeps no queue, only the newest revision that was not written yet, and
/// whether there is news about who is connected or about conversations. So ten changes in a row can become one event and nothing can overflow.</summary>
public sealed class Subscription : IDisposable
{
    private readonly EventTimes _times;
    private readonly CancellationTokenSource _ended;
    private readonly CancellationToken _end;
    private readonly CancellationToken _clientGone;
    private readonly Action<Subscription> _forget;
    private readonly Lock _lock = new();

    /// <summary>Only says that there is something to write.</summary>
    private readonly Channel<bool> _news = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private long _newest;
    private long? _unwritten;
    private bool _presence;
    private bool _conversations;
    private string? _reason;

    internal Subscription(
        Guid device, Guid? id, EventTimes times, CancellationTokenSource ended, Action<Subscription> forget, CancellationToken clientGone)
    {
        Metrics.StreamsOpen.Add(1);
        _clientGone = clientGone;
        Device = device;
        Id = id;
        _times = times;
        _ended = ended;
        _end = ended.Token;
        _forget = forget;
    }

    public Guid Device { get; }

    /// <summary>Chosen by the client, the same for every attempt of one page.</summary>
    public Guid? Id { get; }

    /// <summary>Writes <c>sync</c> and then news and heartbeats until the stream is closed.</summary>
    /// <returns><c>false</c> if the client has taken nothing for too long.</returns>
    public async Task<bool> WriteToAsync(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        try
        {
            await WriteAsync(output, "sync", "{}").ConfigureAwait(false);
            Task<bool> news = _news.Reader.WaitToReadAsync(_end).AsTask();
            while (true)
            {
                await ((Task)news).WaitAsync(_times.Heartbeat, _end).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _end.ThrowIfCancellationRequested();
                if (!news.IsCompleted)
                {
                    await WriteAsync(output, "heartbeat", "{}").ConfigureAwait(false);
                    continue;
                }

                while (_news.Reader.TryRead(out _))
                {
                    (long? revision, bool presence, bool conversations) = Take();
                    if (revision is not null)
                    {
                        await WriteAsync(output, "call", string.Create(CultureInfo.InvariantCulture, $"{{\"revision\":{revision}}}")).ConfigureAwait(false);
                    }

                    if (presence)
                    {
                        await WriteAsync(output, "presence", "{}").ConfigureAwait(false);
                    }

                    if (conversations)
                    {
                        await WriteAsync(output, "conversations", "{}").ConfigureAwait(false);
                    }
                }

                news = _news.Reader.WaitToReadAsync(_end).AsTask();
            }
        }
        catch (OperationCanceledException)
        {
            if (_end.IsCancellationRequested)
            {
                return true;
            }

            _reason ??= "slow";
            return false;
        }
        catch (IOException)
        {
            return true; // The client has gone.
        }
    }

    public void Dispose()
    {
        _forget(this);
        lock (_lock)
        {
            string reason = _reason ?? (_clientGone.IsCancellationRequested ? "client" : "server");
            Metrics.StreamsOpen.Add(-1);
            Metrics.StreamsClosed.Add(1, new KeyValuePair<string, object?>("reason", reason));
            _ended.Dispose();
        }
    }

    internal void Announce(long revision)
    {
        lock (_lock)
        {
            if (revision > _newest)
            {
                _newest = revision;
                _unwritten = revision;
                _news.Writer.TryWrite(true);
            }
        }
    }

    internal void AnnouncePresence()
    {
        lock (_lock)
        {
            _presence = true;
            _news.Writer.TryWrite(true);
        }
    }

    /// <summary>Says only that something has changed; never what.</summary>
    internal void AnnounceConversations()
    {
        lock (_lock)
        {
            _conversations = true;
            _news.Writer.TryWrite(true);
        }
    }

    /// <summary>It writes nothing more, also no heartbeat. So a client notices even if the connection
    /// itself stays open.</summary>
    /// <param name="reason">For the metrics: one of a few words.</param>
    internal void Close(string reason)
    {
        lock (_lock)
        {
            _reason ??= reason;
            if (!_end.IsCancellationRequested)
            {
                try
                {
                    _ended.CancelAfter(TimeSpan.Zero); // Not here, so that whoever announces never waits for a stream.
                }
                catch (ObjectDisposedException)
                {
                    // Closed already.
                }
            }
        }
    }

    private (long? Revision, bool Presence, bool Conversations) Take()
    {
        lock (_lock)
        {
            (long? revision, bool presence, bool conversations) = (_unwritten, _presence, _conversations);
            (_unwritten, _presence, _conversations) = (null, false, false);
            return (revision, presence, conversations);
        }
    }

    private async Task WriteAsync(Stream output, string name, string data)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_end);
        limit.CancelAfter(_times.Write);
        await output.WriteAsync(Encoding.UTF8.GetBytes($"event: {name}\ndata: {data}\n\n"), limit.Token).ConfigureAwait(false);
        await output.FlushAsync(limit.Token).ConfigureAwait(false);
    }
}
