using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Events;

/// <summary>The open event streams of all devices, only in memory. Announcing sets a number in each
/// stream and cannot block; every stream writes for itself.</summary>
public sealed class Subscriptions(DatabaseOwner owner, EventTimes times, IHostApplicationLifetime lifetime, DeviceConnections connections)
    : INotifier, ITypingNotices
{
    /// <summary>One per tab. One too many is refused and does not close the others: otherwise two tabs
    /// could take turns forever.</summary>
    public const int MaxPerDevice = 10;

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<Subscription>> _byUser = [];

    /// <summary>The devices that are connected now.</summary>
    public IReadOnlySet<Guid> Devices
    {
        get
        {
            lock (_lock)
            {
                return _byUser.Values.SelectMany(open => open).Select(stream => stream.Device).ToHashSet();
            }
        }
    }

    /// <summary>The users of these devices.</summary>
    public IReadOnlySet<Guid> Users
    {
        get
        {
            lock (_lock)
            {
                return _byUser.Where(entry => entry.Value.Count > 0).Select(entry => entry.Key).ToHashSet();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _byUser.Values.Sum(streams => streams.Count);
            }
        }
    }

    /// <summary>Registers a stream. From here on no change is missed, so check only afterwards
    /// whether the device is still signed in, and then begin to write.</summary>
    /// <param name="user">Whose changes.</param>
    /// <param name="device">Which device listens.</param>
    /// <param name="id">A stream of this device with the same ID is closed. The server may not notice for
    /// many minutes that a connection is broken, and a client that comes back again and again would
    /// otherwise be refused at some point.</param>
    /// <param name="clientGone">Fires when the client closes the connection.</param>
    /// <returns><c>null</c> if the device has <see cref="MaxPerDevice"/> open streams already.</returns>
    /// <exception cref="ChangeRefusedException">This server does not own the database at the moment,
    /// so it does not learn about changes.</exception>
    public Subscription? Open(Guid user, Guid device, Guid? id, CancellationToken clientGone)
    {
        Ownership ownership = owner.Current ?? throw new ChangeRefusedException(ChangeRefusal.NotOwner);
        lock (_lock)
        {
            if (!_byUser.TryGetValue(user, out List<Subscription>? streams))
            {
                _byUser[user] = streams = [];
            }

            if (id is not null && streams.Find(open => open.Device == device && open.Id == id) is { } before)
            {
                before.Close("replaced");
                streams.Remove(before);
                connections.Closed(device);
            }

            if (streams.Count(open => open.Device == device) >= MaxPerDevice)
            {
                return null;
            }

            Subscription stream = new(device, id, times, CancellationTokenSource.CreateLinkedTokenSource(clientGone, ownership.Lost, lifetime.ApplicationStopping), Forget, clientGone);
            streams.Add(stream);
            connections.Opened(device);
            return stream;
        }

        void Forget(Subscription closed)
        {
            lock (_lock)
            {
                if (_byUser.TryGetValue(user, out List<Subscription>? streams) && streams.Remove(closed))
                {
                    connections.Closed(closed.Device);
                    if (streams.Count == 0)
                    {
                        _byUser.Remove(user);
                    }
                }
            }
        }
    }

    public void Changed(IReadOnlyDictionary<Guid, long> revisions)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        foreach ((Guid user, long revision) in revisions)
        {
            foreach (Subscription stream in Of(user))
            {
                stream.Announce(revision);
            }
        }
    }

    /// <summary>The user has to ask again who is connected.</summary>
    public void AnnouncePresence(Guid user)
    {
        foreach (Subscription stream in Of(user))
        {
            stream.AnnouncePresence();
        }
    }

    public void ConversationsChanged(IReadOnlyDictionary<Guid, HashSet<Guid>> news)
    {
        ArgumentNullException.ThrowIfNull(news);
        foreach ((Guid user, HashSet<Guid> conversations) in news)
        {
            foreach (Subscription stream in Of(user))
            {
                stream.AnnounceConversations(conversations);
            }
        }
    }

    public void Typing(Guid conversation, Guid user, Guid? thread, IReadOnlyCollection<Guid> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        foreach (Subscription stream in users.SelectMany(Of))
        {
            stream.AnnounceTyping(conversation, user, thread);
        }
    }

    public void SignedOut(IReadOnlyCollection<Guid> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        Subscription[] streams;
        lock (_lock)
        {
            streams = [.. _byUser.Values.SelectMany(open => open).Where(stream => devices.Contains(stream.Device))];
        }

        foreach (Subscription stream in streams)
        {
            stream.Close("signed_out");
        }
    }

    /// <summary>The clients come back and read what is true.</summary>
    public void Uncertain(IReadOnlyCollection<Guid> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        foreach (Subscription stream in users.SelectMany(Of))
        {
            stream.Close("uncertain");
        }
    }

    private Subscription[] Of(Guid user)
    {
        lock (_lock)
        {
            return _byUser.TryGetValue(user, out List<Subscription>? streams) ? [.. streams] : [];
        }
    }
}
