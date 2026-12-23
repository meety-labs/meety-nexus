using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Meety.Nexus.Server.Notifications;

public enum Registering
{
    Saved,
    UnknownProvider,
    Invalid,

    /// <summary>Another user's device has the same destination.</summary>
    Taken,
}

/// <summary>One registration to wake for one call. <c>Missed</c>: the call is over and the recipient has missed it;
/// otherwise it rings. <c>Deadline</c>: the wake is of no use after it. <c>Keep</c>: until then the call can
/// still come back in the same role, so what has been sent for it must be remembered.</summary>
internal sealed record Wake(
    Guid CallId, DateTimeOffset Deadline, Guid BindingId, string Provider, int Format, long Generation, string Registration, bool Missed = false)
{
    public DateTimeOffset Keep { get; init; } = Deadline;
}

/// <summary>One page of the devices to wake. <c>More</c>: the next page may have some.</summary>
internal sealed record WakePage(List<Wake> Wakes, bool More);

/// <summary>Which devices a provider can wake. Every change by a device is checked like any other change of
/// the device's user.</summary>
public sealed class NotificationService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, NotificationProviders providers, IDataProtectionProvider protection, TimeProvider time,
    Microsoft.Extensions.Options.IOptions<CallOptions> callOptions)
{
    /// <summary>What a provider keeps, before encryption.</summary>
    public const int MaxStoredLength = 4_096;

    /// <summary>A device that listens says within this time that it rings, and is not woken: otherwise
    /// an open page would show the call twice.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    /// <summary>A missed call is told about once, if a device can be reached within this time after its end.</summary>
    internal static readonly TimeSpan MissedWindow = TimeSpan.FromMinutes(10);

    private const string Purpose = "Meety.Nexus.Notifications";

    /// <returns>The providers for which this device has a registration.</returns>
    public async Task<string[]> RegisteredAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.NotificationBindings.Where(row => row.DeviceId == device.DeviceId)
                .OrderBy(row => row.Provider).Select(row => row.Provider).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Saves the registration of this device for the provider, in place of an earlier one. The same
    /// registration again changes nothing. A destination that another device of the same user had moves here.</summary>
    public async Task<Registering> SaveAsync(SignedInDevice device, string providerId, JsonElement registration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (providers.Find(providerId) is not { } provider)
        {
            return Registering.UnknownProvider;
        }

        if (provider.Read(registration) is not { } read || read.Stored.Length > MaxStoredLength)
        {
            return Registering.Invalid;
        }

        byte[] fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes($"{provider.Id}\n{read.Destination}"));
        string encrypted = For(provider.Id).Protect(read.Stored);
        Guid me = device.User.Id;
        try
        {
            return await changes.RunAsync([me], async change =>
            {
                await change.RequireSignedInAsync(device).ConfigureAwait(false);
                NexusDbContext database = change.Database;
                var holder = await database.NotificationBindings.Where(row => row.Provider == provider.Id && row.Fingerprint == fingerprint)
                    .Join(database.Devices, row => row.DeviceId, row => row.Id, (binding, owner) => new { Binding = binding, owner.UserId })
                    .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
                if (holder is { } other && other.Binding.DeviceId != device.DeviceId)
                {
                    if (other.UserId != me)
                    {
                        return Registering.Taken;
                    }

                    database.NotificationBindings.Remove(other.Binding);
                    await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                }

                NotificationBinding? present = await database.NotificationBindings
                    .SingleOrDefaultAsync(row => row.DeviceId == device.DeviceId && row.Provider == provider.Id, CancellationToken.None).ConfigureAwait(false);
                if (present is null)
                {
                    database.NotificationBindings.Add(new NotificationBinding
                    {
                        Id = Guid.NewGuid(),
                        DeviceId = device.DeviceId,
                        Provider = provider.Id,
                        Format = provider.Format,
                        Generation = 1,
                        Registration = encrypted,
                        Fingerprint = fingerprint,
                        CreatedAt = change.Now,
                    });
                }
                else if (!present.Fingerprint.AsSpan().SequenceEqual(fingerprint) || present.Format != provider.Format
                    || Unprotect(provider.Id, present.Registration) != read.Stored)
                {
                    present.Format = provider.Format;
                    present.Generation++;
                    present.Registration = encrypted;
                    present.Fingerprint = fingerprint;
                    present.CreatedAt = change.Now;
                }

                return Registering.Saved;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another device has registered the same destination at the same moment.
            return Registering.Taken;
        }
    }

    /// <summary>Whether the devices of the own user are woken for new messages.</summary>
    public async Task<bool> NotifiesMessagesAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users.Where(user => user.Id == device.User.Id).Select(user => (bool?)user.NotifiesMessages)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new SignedOutException();
        }
    }

    /// <summary>The own devices learn of it with a new revision.</summary>
    public Task SetNotifiesMessagesAsync(SignedInDevice device, bool notify, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (await change.Database.Users.Where(user => user.Id == me && user.NotifiesMessages != notify)
                .ExecuteUpdateAsync(set => set.SetProperty(user => user.NotifiesMessages, notify), CancellationToken.None).ConfigureAwait(false) > 0)
            {
                await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>Also for a provider that is switched off or unknown, so that a device can always clean up.</summary>
    public Task RemoveAsync(SignedInDevice device, string providerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return changes.RunAsync([device.User.Id], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            return await change.Database.NotificationBindings.Where(row => row.DeviceId == device.DeviceId && row.Provider == providerId)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>The first page of both kinds, for tests.</summary>
    internal async Task<List<Wake>> WakesAsync(int limit, CancellationToken cancellationToken) =>
        [.. (await WakesAsync(false, 0, limit, cancellationToken).ConfigureAwait(false)).Wakes,
            .. (await WakesAsync(true, 0, limit, cancellationToken).ConfigureAwait(false)).Wakes];

    /// <summary>The devices that can be woken now, oldest call first, in a fixed order so that pages follow each
    /// other. For a call that rings (<paramref name="missed"/> false): the recipient's devices with a
    /// registration of a working provider that have not said within <see cref="Grace"/> that they ring. For a
    /// call that the recipient has missed and not seen: all their devices with a registration, within
    /// <see cref="MissedWindow"/>.</summary>
    internal async Task<WakePage> WakesAsync(bool missed, int skip, int limit, CancellationToken cancellationToken)
    {
        string[] working = providers.Working();
        if (working.Length == 0)
        {
            return new WakePage([], false);
        }

        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            DateTimeOffset now = time.GetUtcNow();
            var candidates = missed ? Missed(database, now - MissedWindow) : Ringing(database, now, now - Grace);
            var rows = await candidates
                .Where(row => working.Contains(row.Provider))
                .OrderBy(row => row.At).ThenBy(row => row.CallId).ThenBy(row => row.Id)
                .Skip(skip).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);

            // A call rings at most this long: connecting, and ringing from a report just before its end.
            CallOptions times = callOptions.Value;
            TimeSpan longest = TimeSpan.FromSeconds(times.ConnectingSeconds + times.RingingSeconds);
            List<Wake> wakes = [];
            foreach (var row in rows)
            {
                if (providers.Find(row.Provider) is { } provider && row.Format == provider.Format
                    && Unprotect(row.Provider, row.Registration) is { } registration)
                {
                    wakes.Add(new Wake(row.CallId, row.Deadline, row.Id, row.Provider, row.Format, row.Generation, registration, missed)
                    {
                        Keep = missed ? row.Deadline : row.At + longest,
                    });
                }
            }

            return new WakePage(wakes, rows.Count == limit);
        }
    }

    private static IQueryable<Candidate> Ringing(NexusDbContext database, DateTimeOffset now, DateTimeOffset began) =>
        from call in database.Calls
        where (call.State == CallState.Connecting || call.State == CallState.Notified || call.State == CallState.Ringing) && call.Deadline > now && call.CreatedAt <= began
        join device in database.Devices on call.RecipientId equals device.UserId
        join binding in database.NotificationBindings on device.Id equals binding.DeviceId
        where !database.RingingReports.Any(report => report.CallId == call.Id && report.DeviceId == device.Id)
        select new Candidate
        {
            CallId = call.Id,
            At = call.CreatedAt,
            Deadline = call.Deadline!.Value,
            Id = binding.Id,
            Provider = binding.Provider,
            Format = binding.Format,
            Generation = binding.Generation,
            Registration = binding.Registration,
        };

    private static IQueryable<Candidate> Missed(NexusDbContext database, DateTimeOffset since) =>
        from call in database.Calls.Missed()
        where call.EndedAt > since && !call.SeenByRecipient
        join device in database.Devices on call.RecipientId equals device.UserId
        join binding in database.NotificationBindings on device.Id equals binding.DeviceId
        select new Candidate
        {
            CallId = call.Id,
            At = call.EndedAt!.Value,
            Deadline = call.EndedAt!.Value + MissedWindow,
            Id = binding.Id,
            Provider = binding.Provider,
            Format = binding.Format,
            Generation = binding.Generation,
            Registration = binding.Registration,
        };

    /// <summary>Removes the registration, unless the device has replaced it since.</summary>
    internal Task ForgetAsync(Wake wake, Ownership ownership, CancellationToken cancellationToken) =>
        ForgetAsync(wake.BindingId, wake.Generation, ownership, cancellationToken);

    /// <inheritdoc cref="ForgetAsync(Wake, Ownership, CancellationToken)"/>
    internal Task ForgetAsync(Guid binding, long generation, Ownership ownership, CancellationToken cancellationToken) =>
        changes.RunAsync([], change => change.Database.NotificationBindings.Where(row => row.Id == binding && row.Generation == generation)
            .ExecuteDeleteAsync(CancellationToken.None), cancellationToken, ownership);

    /// <summary>A stored registration as its provider reads it; <c>null</c> if the provider or its format has changed, or
    /// the keys were lost.</summary>
    internal string? Readable(string provider, int format, string stored) =>
        providers.Find(provider) is { } found && found.Format == format ? Unprotect(provider, stored) : null;

    private string? Unprotect(string provider, string registration)
    {
        try
        {
            return For(provider).Unprotect(registration);
        }
        catch (CryptographicException)
        {
            return null; // The keys were lost. The device registers again when it starts.
        }
    }

    private IDataProtector For(string provider) => protection.CreateProtector(Purpose, provider);

    /// <summary>A registration for a call. <c>At</c>: when the call began, or for a missed one, ended: the order of the pages.</summary>
    private sealed class Candidate
    {
        public Guid CallId { get; init; }

        public DateTimeOffset At { get; init; }

        public DateTimeOffset Deadline { get; init; }

        public Guid Id { get; init; }

        public required string Provider { get; init; }

        public int Format { get; init; }

        public long Generation { get; init; }

        public required string Registration { get; init; }
    }

}
