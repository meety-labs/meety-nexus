using System.Net;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Only one server changes the database, also when a connection breaks without notice.</summary>
public sealed class DatabaseOwnerTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    /// <summary>The server does not look at its connection during the test. Background work has to be off as
    /// well, because every refused change makes it look.</summary>
    private static readonly DatabaseOwnerTimes NeverChecks = RunningServer.ShortTimes with { Check = TimeSpan.FromHours(1) };

    [Fact]
    public async Task Start_EmptyDatabase_CreatesTablesAndBecomesReady()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);

        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync("/health/live"));
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync("/health/ready"));
        Assert.Equal(server.Owner.Current!.Id, await PostgresServer.ReadAsync<Guid>(connection, "SELECT owner FROM instance"));
    }

    [Fact]
    public async Task Start_AnotherServerRuns_StopsAndLeavesTheOwnerAlone()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer first = await RunningServer.StartReadyAsync(connection);

        await using RunningServer second = await RunningServer.StartAsync(connection);

        Assert.Equal(ExitCodes.AnotherInstance, await second.UntilStoppedAsync());
        Assert.Null(second.Owner.Current);
        Assert.Equal(first.Owner.Current!.Id, await PostgresServer.ReadAsync<Guid>(connection, "SELECT owner FROM instance"));
        await ChangesTests.AddUserAsync(first, "still-works");
    }

    [Fact]
    public async Task Start_TheOtherServerStopsInTime_TakesOver()
    {
        string connection = await postgres.CreateDatabaseAsync();
        RunningServer first = await RunningServer.StartReadyAsync(connection);
        Guid before = first.Owner.Current!.Id;
        await using RunningServer second = await RunningServer.StartAsync(connection, RunningServer.ShortTimes with { OtherInstance = TimeSpan.FromSeconds(15) });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await second.StatusAsync("/health/ready"));

        await first.DisposeAsync();

        await second.UntilAsync(() => second.Owner.Current is not null);
        Assert.NotEqual(before, second.Owner.Current!.Id);
    }

    [Fact]
    public async Task Start_DatabaseIsAway_IsAliveButNotReadyAndThenStops()
    {
        // Long enough that the server is still there for the questions below, also when many tests start at once: with less
        // it could stop before it listened.
        await using RunningServer server = await RunningServer.StartAsync(
            "Host=127.0.0.1;Port=1;Database=nexus;Username=nexus", RunningServer.ShortTimes with { DatabaseAtStart = TimeSpan.FromSeconds(10) });

        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync("/health/live"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await server.StatusAsync("/health/ready"));
        ChangeRefusedException refused = await Assert.ThrowsAsync<ChangeRefusedException>(() => ChangesTests.AddUserAsync(server, "alice"));
        Assert.Equal(ChangeRefusal.NotOwner, refused.Refusal);
        Assert.Equal(ExitCodes.DatabaseUnavailable, await server.UntilStoppedAsync());
    }

    [Fact]
    public async Task Connection_Breaks_ChangesAreRefusedUntilItIsBack()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(
            connection, RunningServer.ShortTimes with { OtherInstance = TimeSpan.FromSeconds(15) }); // It stops if the lock is away for longer.
        Ownership before = server.Owner.Current!;

        // Somebody else keeps the lock for a moment, so the server cannot have it back at once.
        await using NpgsqlConnection other = await StealLockAsync(connection);
        await server.UntilAsync(() => before.Lost.IsCancellationRequested);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await server.StatusAsync("/health/ready"));
        ChangeRefusedException refused = await Assert.ThrowsAsync<ChangeRefusedException>(() => ChangesTests.AddUserAsync(server, "alice"));
        Assert.Equal(ChangeRefusal.NotOwner, refused.Refusal);

        await other.CloseAsync();
        await server.UntilAsync(() => server.Owner.Current is not null);
        await ChangesTests.AddUserAsync(server, "alice");
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync("/health/ready"));
    }

    [Fact]
    public async Task Connection_BreaksAndAnotherServerTakesOver_Stops()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);

        await using NpgsqlConnection other = await StealLockAsync(connection);

        Assert.Equal(ExitCodes.AnotherInstance, await server.UntilStoppedAsync());
    }

    /// <summary>The dangerous case: the old server has noticed nothing and goes on.</summary>
    [Fact]
    public async Task Takeover_OldServerHasNotNoticed_CannotChangeAnythingAnymore()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer old = await RunningServer.StartReadyAsync(connection, NeverChecks, RunningServer.WithoutBackgroundWork);
        Guid alice = await ChangesTests.AddUserAsync(old, "alice");
        await FreeLockAsync(connection);
        await using RunningServer next = await RunningServer.StartReadyAsync(connection);
        Assert.NotNull(old.Owner.Current); // It still believes that it is the owner.

        ChangeRefusedException refused = await Assert.ThrowsAsync<ChangeRefusedException>(
            () => old.Changes.RunAsync([alice], change => ChangesTests.RaiseRevisionAsync(change, alice), Cancelled));

        Assert.Equal(ChangeRefusal.NotOwner, refused.Refusal);
        Assert.Equal(0, await ChangesTests.RevisionAsync(connection));
        Assert.Equal(1, await next.Changes.RunAsync([alice], change => ChangesTests.RaiseRevisionAsync(change, alice), Cancelled));

        // The refusal made the old server look, and it stops.
        Assert.Equal(ExitCodes.AnotherInstance, await old.UntilStoppedAsync());
    }

    [Fact]
    public async Task Takeover_WaitsForAChangeThatIsStillRunning()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer old = await RunningServer.StartReadyAsync(connection, NeverChecks, RunningServer.WithoutBackgroundWork);
        Guid alice = await ChangesTests.AddUserAsync(old, "alice");
        TaskCompletionSource running = new();
        TaskCompletionSource release = new();
        Task<long> change = old.Changes.RunAsync([alice], async inside =>
        {
            running.TrySetResult();
            await release.Task;
            return await ChangesTests.RaiseRevisionAsync(inside, alice);
        }, Cancelled);
        await running.Task;
        await FreeLockAsync(connection);

        await using RunningServer next = await RunningServer.StartAsync(connection);
        await Task.Delay(1000, Cancelled);
        Assert.Null(next.Owner.Current);
        release.SetResult();

        Assert.Equal(1, await change);
        await next.UntilAsync(() => next.Owner.Current is not null);
    }

    [Fact]
    public async Task Owner_IsDifferentAfterARestoreWhileRunning_TakesOverAnew()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Ownership before = server.Owner.Current!;

        await PostgresServer.ExecuteAsync(connection, "UPDATE instance SET owner = gen_random_uuid()");

        await server.UntilAsync(() => before.Lost.IsCancellationRequested && server.Owner.Current is not null);
        Assert.NotEqual(before.Id, server.Owner.Current!.Id);
        await ChangesTests.AddUserAsync(server, "alice");
    }

    /// <summary>Work from before the loss must not be finished afterwards, although the server may change
    /// the database again.</summary>
    [Fact]
    public async Task ChangeThatBelongsToAnOwnership_IsRefusedUnderTheNextOne()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await ChangesTests.AddUserAsync(server, "alice");
        Ownership before = server.Owner.Current!;
        Assert.Equal(1, await ChangeAsync(before));

        await FreeLockAsync(connection);
        await server.UntilAsync(() => server.Owner.Current is { } now && now != before);

        ChangeRefusedException refused = await Assert.ThrowsAsync<ChangeRefusedException>(() => ChangeAsync(before));
        Assert.Equal((ChangeRefusal.NotOwner, 1), (refused.Refusal, await ChangesTests.RevisionAsync(connection)));
        Assert.Equal(2, await ChangeAsync(server.Owner.Current));
        Assert.Equal(3, await ChangeAsync(null));

        Task<long> ChangeAsync(Ownership? during) =>
            server.Changes.RunAsync([alice], change => ChangesTests.RaiseRevisionAsync(change, alice), Cancelled, during);
    }

    [Fact]
    public async Task Start_TablesAreOldAndUpdatingIsOff_StopsUntilMigrated()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using (RunningServer refused = await RunningServer.StartAsync(connection, migrate: false))
        {
            Assert.Equal(ExitCodes.SchemaMismatch, await refused.UntilStoppedAsync());
        }

        Assert.Equal(ExitCodes.Stopped, await NexusServer.RunAsync(["migrate", $"--Nexus:Database:ConnectionString={connection}"]));

        await using RunningServer server = await RunningServer.StartAsync(connection, migrate: false);
        await server.UntilAsync(() => server.Owner.Current is not null);
    }

    [Fact]
    public async Task Start_TablesAreFromANewerVersion_Stops()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using (await RunningServer.StartReadyAsync(connection))
        {
        }

        await PostgresServer.ExecuteAsync(connection, "INSERT INTO \"__EFMigrationsHistory\" VALUES ('99990101000000_Future', '99')");

        await using RunningServer server = await RunningServer.StartAsync(connection);
        Assert.Equal(ExitCodes.SchemaMismatch, await server.UntilStoppedAsync());
    }

    [Fact]
    public async Task RunAsync_SettingMissing_EndsWithItsOwnCode() =>
        Assert.Equal(ExitCodes.SettingsRefused, await NexusServer.RunAsync([]));

    /// <summary>The real entry point, from start to exit.</summary>
    [Fact]
    public async Task RunAsync_WordThatIsNoCommand_DoesNotStartAServer() =>
        Assert.Equal(ExitCodes.Unexpected, await NexusServer.RunAsync(["usr", "create", "alice"]));

    [Fact]
    public async Task RunAsync_ServerStopsByItself_EndsWithTheReason()
    {
        string connection = await postgres.CreateDatabaseAsync();
        string folder = Directory.CreateTempSubdirectory("nexus-").FullName;

        int code = await NexusServer.RunAsync(
            ["--urls=http://127.0.0.1:0", $"--Nexus:Database:ConnectionString={connection}", "--Nexus:Database:MigrateAtStart=false",
             "--Nexus:PublicBaseUrl=https://nexus.test", "--Nexus:Meety:PublicUrl=https://meet.test", "--Nexus:Meety:ApiKey=key", $"--Nexus:Admin:SocketPath={folder}/admin.sock"]);

        Directory.Delete(folder, recursive: true);
        Assert.Equal(ExitCodes.SchemaMismatch, code);
    }

    [Fact]
    public async Task RunAsync_HasToStopWhileItStarts_EndsWithTheReason()
    {
        string folder = Directory.CreateTempSubdirectory("nexus-").FullName;
        WebApplication app = NexusServer.Create(
            ["--urls=http://127.0.0.1:0", $"--Nexus:Database:ConnectionString={await postgres.CreateDatabaseAsync()}",
             "--Nexus:PublicBaseUrl=https://nexus.test", "--Nexus:Meety:PublicUrl=https://meet.test", "--Nexus:Meety:ApiKey=key", $"--Nexus:Admin:SocketPath={folder}/admin.sock"],
            builder => builder.Services.Insert(0, ServiceDescriptor.Singleton<IHostedService, StopsAtOnce>()));
        await using (app)
        {
            Assert.Equal(ExitCodes.SchemaMismatch, await NexusServer.RunAsync(app));
        }

        Directory.Delete(folder, recursive: true);
    }

    private sealed class StopsAtOnce(ServerExit exit) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            exit.Stop(ExitCodes.SchemaMismatch);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Ends the connection that holds the instance lock, as a broken network would.</summary>
    private static async Task FreeLockAsync(string connection)
    {
        const string Holder = "FROM pg_locks JOIN pg_database d ON d.oid = database WHERE locktype = 'advisory' AND datname = current_database()";
        int holder = await PostgresServer.ReadAsync<int>(connection, $"SELECT pid {Holder}");
        await PostgresServer.ExecuteAsync(connection, $"SELECT pg_terminate_backend({holder})");

        // Not until the lock is free: a server that checks may have it again at once.
        while (await PostgresServer.ReadAsync<long>(connection, $"SELECT count(*) {Holder} AND pid = {holder}") > 0)
        {
            await Task.Delay(10, Cancelled);
        }
    }

    /// <summary>Takes the lock in the moment in which it becomes free.</summary>
    private static async Task<NpgsqlConnection> StealLockAsync(string connection)
    {
        NpgsqlConnection other = new(connection);
        await other.OpenAsync(Cancelled);
        await using NpgsqlCommand command = new($"SELECT pg_advisory_lock({DatabaseOwner.LockKey})", other);
        Task waiting = command.ExecuteNonQueryAsync(Cancelled);
        await PostgresServer.ExecuteAsync(connection, "SELECT pg_terminate_backend(pid) FROM pg_locks JOIN pg_database d ON d.oid = database WHERE locktype = 'advisory' AND granted AND datname = current_database()");
        await waiting;
        return other;
    }
}
