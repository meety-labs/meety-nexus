namespace Meety.Nexus.Server.Accounts;

/// <summary>When each device last had an event stream open, only in memory. After a start of the server every device
/// counts as connected until then: what it missed before cannot be told apart from what it saw.</summary>
public sealed class DeviceConnections(TimeProvider time)
{
    private readonly DateTimeOffset _started = time.GetUtcNow();
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, int> _open = [];
    private readonly Dictionary<Guid, DateTimeOffset> _closed = [];

    public void Opened(Guid device)
    {
        lock (_lock)
        {
            _open[device] = _open.GetValueOrDefault(device) + 1;
        }
    }

    public void Closed(Guid device)
    {
        lock (_lock)
        {
            int left = _open.GetValueOrDefault(device) - 1;
            if (left > 0)
            {
                _open[device] = left;
                return;
            }

            _open.Remove(device);
            _closed[device] = time.GetUtcNow();
        }
    }

    /// <summary>Now while it is connected; otherwise when its last stream closed, or the start of the server.</summary>
    public DateTimeOffset LastConnected(Guid device)
    {
        lock (_lock)
        {
            return _open.ContainsKey(device) ? time.GetUtcNow()
                : _closed.TryGetValue(device, out DateTimeOffset closed) ? closed
                : _started;
        }
    }
}
