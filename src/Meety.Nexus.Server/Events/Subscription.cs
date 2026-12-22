using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Meety.Nexus.Server.Diagnostics;

namespace Meety.Nexus.Server.Events;

/// <summary>One open event stream of a device. It keeps no queue, only the newest revision that was not written yet,
/// whether there is news about who is connected or about conversations, and at most a few notices of typing. So ten
/// changes in a row can become one event and nothing can overflow.</summary>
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
    /// <summary>The conversations that have changed since the last event; <c>null</c> when they were too many.</summary>
    private HashSet<Guid>? _changed = [];

    /// <summary>Who is typing where, not written yet. Small, because it only says "now".</summary>
    private readonly List<(Guid Conversation, Guid User, Guid? Thread)> _typing = [];
    private string? _reason;

    /// <summary>More typing at once is dropped: the next notice comes in a few seconds anyway.</summary>
    internal const int MaxTyping = 16;

    /// <summary>More changed conversations than this between two events: the event names none, and the client looks at all.</summary>
    internal const int MaxNamed = 16;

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
                    (long? revision, bool presence, Guid[]? conversations, (Guid, Guid, Guid?)[] typing) = Take();
                    if (revision is not null)
                    {
                        await WriteAsync(output, "call", string.Create(CultureInfo.InvariantCulture, $"{{\"revision\":{revision}}}")).ConfigureAwait(false);
                    }

                    if (presence)
                    {
                        await WriteAsync(output, "presence", "{}").ConfigureAwait(false);
                    }

                    if (conversations is not null)
                    {
                        // Without IDs: all of them.
                        string data = conversations.Length == 0 ? "{}" : $"{{\"ids\":[{string.Join(',', conversations.Select(id => $"\"{id}\""))}]}}";
                        await WriteAsync(output, "conversations", data).ConfigureAwait(false);
                    }

                    foreach ((Guid conversation, Guid user, Guid? thread) in typing)
                    {
                        string where = thread is { } root ? $"\"{root}\"" : "null";
                        await WriteAsync(output, "typing", $"{{\"conversation\":\"{conversation}\",\"user\":\"{user}\",\"thread\":{where}}}")
                            .ConfigureAwait(false);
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

    /// <summary>Says which conversations have changed, never what: only IDs, as for typing.</summary>
    internal void AnnounceConversations(IEnumerable<Guid> conversations)
    {
        lock (_lock)
        {
            _conversations = true;
            if (_changed is not null)
            {
                _changed.UnionWith(conversations);
                if (_changed.Count > MaxNamed)
                {
                    _changed = null;
                }
            }

            _news.Writer.TryWrite(true);
        }
    }

    /// <summary>Only IDs: who is typing in which conversation or thread.</summary>
    internal void AnnounceTyping(Guid conversation, Guid user, Guid? thread)
    {
        lock (_lock)
        {
            if (_typing.Count < MaxTyping && !_typing.Contains((conversation, user, thread)))
            {
                _typing.Add((conversation, user, thread));
                _news.Writer.TryWrite(true);
            }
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

    /// <returns><c>Conversations</c>: <c>null</c> without news, empty for all of them.</returns>
    private (long? Revision, bool Presence, Guid[]? Conversations, (Guid, Guid, Guid?)[] Typing) Take()
    {
        lock (_lock)
        {
            (long? revision, bool presence) = (_unwritten, _presence);
            Guid[]? conversations = _conversations ? [.. _changed ?? []] : null;
            (_unwritten, _presence, _conversations, _changed) = (null, false, false, []);
            (Guid, Guid, Guid?)[] typing = [.. _typing];
            _typing.Clear();
            return (revision, presence, conversations, typing);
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
