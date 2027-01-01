using System.Data.Common;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using AiTestLab.Infrastructure.Persistence;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Exercises committed writes and rollback on the explicitly selected local development cluster.</summary>
[Trait("Category", "PostgreSQL")]
public sealed partial class PostgresTestRunRepositoryIntegrationTests : IAsyncLifetime
{
    private const string ClusterVariable = "AITESTLAB_TEST_CLUSTER_ID";
    private TestRun _run = new($"repository-test-{Guid.NewGuid():N}",
        DateTimeOffset.UnixEpoch.AddTicks(7).ToOffset(TimeSpan.FromMinutes(-210)));
    private readonly NpgsqlConnection _connection = new();
    private bool _verified;
    private readonly List<TestRun> _additionalRuns = [];

    /// <summary>Checks the local server identity on the same open connection used by every context.</summary>
    public async Task InitializeAsync()
    {
        _connection.ConnectionString = (await LocalSettingsAsync()).ConnectionString;
        await _connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT system_identifier::text FROM pg_control_system() WHERE current_database() = 'aitestlab_dev'",
            _connection);
        Assert.Equal(Environment.GetEnvironmentVariable(ClusterVariable), (string?)await command.ExecuteScalarAsync());
        _verified = true;
    }

    private static async Task<NpgsqlConnectionStringBuilder> LocalSettingsAsync()
    {
        var file = Environment.GetEnvironmentVariable("AITESTLAB_PG_PASSWORD_FILE")
            ?? throw new InvalidOperationException("Set the local Compose password file path.");
        return new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 55432, Database = "aitestlab_dev", Username = "aitestlab_local",
            Password = (await File.ReadAllTextAsync(file)).Trim(), Pooling = false, Enlist = false
        };
    }

    /// <summary>Deletes only the committed fixtures and their own readings, in one transaction.</summary>
    public async Task DisposeAsync()
    {
        await using var connection = _connection;
        if (!_verified)
            return;

        await using var context = new Factory(connection).CreateDbContext();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var run in _additionalRuns.Append(_run))
        {
            var fixture = context.TestRuns.Where(row => row.Id == run.Id && row.DeviceId == run.DeviceId);
            if (!await fixture.AnyAsync())
                continue;

            var ids = run.Measurements.Select(item => item.Id).ToArray();
            await context.Measurements.Where(item => item.TestRunId == run.Id && ids.Contains(item.Id))
                .ExecuteDeleteAsync();
            Assert.Equal(1, await fixture.ExecuteDeleteAsync());
        }
        await transaction.CommitAsync();
    }

    /// <summary>A fresh context sees the committed empty run, but never local changes or a duplicate replacement.</summary>
    [LocalPostgresFact]
    public async Task EmptyRun_IsDetachedAndCannotBeOverwritten()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        Assert.Null(await repository.GetByIdAsync(_run.Id));
        await repository.AddAsync(_run);
        var loaded = await repository.GetByIdAsync(_run.Id);
        Assert.NotNull(loaded);
        Assert.Empty(loaded.Measurements);
        loaded.AddMeasurement(Voltage(5));

        var replacement = TestRun.Restore(_run.Id, "Replacement", DateTimeOffset.UtcNow);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddAsync(replacement));
        Assert.IsType<DbUpdateException>(error.InnerException);
        var stored = await repository.GetByIdAsync(_run.Id);
        Assert.NotNull(stored);
        Assert.Equal(_run.DeviceId, stored.DeviceId);
        Assert.Empty(stored.Measurements);
    }

    /// <summary>A separate untracked read preserves identity, exact time, order and failed observations.</summary>
    [LocalPostgresFact]
    public async Task CompleteRun_RoundTripsAcrossContexts()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        _run.AddMeasurement(Voltage(4));
        _run.AddMeasurement(Voltage(7));
        _run.AddMeasurement(Voltage(5.25));
        await repository.AddAsync(_run);

        var loaded = await repository.GetByIdAsync(_run.Id);
        Assert.NotNull(loaded);
        Assert.NotSame(_run, loaded);
        Assert.Equal(_run.Id, loaded.Id);
        Assert.True(_run.StartedAt.EqualsExact(loaded.StartedAt));
        Assert.Equal(_run.Measurements.Select(m => (m.Id, m.Type, m.Unit, m.Value, m.AllowedRange, m.IsWithinRange)),
            loaded.Measurements.Select(m => (m.Id, m.Type, m.Unit, m.Value, m.AllowedRange, m.IsWithinRange)));
        Assert.False(loaded.IsSuccessful);
    }

    /// <summary>A child constraint failure rolls back the parent and retains the original PostgreSQL error.</summary>
    [LocalPostgresFact]
    public async Task ChildFailure_RollsBackGraph()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection, new DuplicatePosition()));
        _run.AddMeasurement(Voltage(5));
        _run.AddMeasurement(Voltage(6));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => repository.AddAsync(_run));
        var postgres = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal("IX_measurements_test_run_id_position", postgres.ConstraintName);
        Assert.Null(await repository.GetByIdAsync(_run.Id));
    }

    /// <summary>Cancellation after the first insert prevents a partial commit.</summary>
    [LocalPostgresFact]
    public async Task CancellationDuringSave_RollsBackGraph()
    {
        using var source = new CancellationTokenSource();
        var repository = new PostgresTestRunRepository(new Factory(_connection, new CancelAfterParent(source)));
        _run.AddMeasurement(Voltage(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.AddAsync(_run, source.Token));
        Assert.True(source.IsCancellationRequested);
        Assert.Null(await repository.GetByIdAsync(_run.Id));
    }

    /// <summary>A missing parent skips the callback and releases the transaction.</summary>
    [LocalPostgresFact]
    public async Task MissingRun_SkipsCallback()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        Assert.Null(await repository.MutateAsync<string>(_run.Id, _ => throw new InvalidOperationException()));
        await repository.AddAsync(_run);
    }

    /// <summary>Sequential commits preserve positions and values. Snapshot reads never save changes.</summary>
    [LocalPostgresFact]
    public async Task Appends_AreVisibleToFreshSnapshots()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        await repository.AddAsync(_run);
        var reader = new GetTestRunService(new PostgresTestRunRepository(new Factory(_connection, new RejectSave())));
        foreach (var value in new[] { 5d, 7d })
        {
            var reading = FixtureReading(value);
            var result = await repository.MutateAsync(_run.Id, run =>
            {
                run.AddMeasurement(reading);
                return reading;
            });
            Assert.Same(reading, result);
            var snapshot = await reader.ExecuteAsync(_run.Id);
            Assert.NotNull(snapshot);
            Assert.True(_run.StartedAt.EqualsExact(snapshot.StartedAt));
            Assert.Equal(_run.Measurements.Select(m => (m.Id, m.Value, m.AllowedRange)),
                snapshot.Measurements.Select(m => (m.Id, m.Value, m.AllowedRange)));
        }

        await using var context = new Factory(_connection).CreateDbContext();
        var rows = await context.Measurements.Where(m => m.TestRunId == _run.Id).OrderBy(m => m.Position)
            .ToListAsync();
        Assert.Equal(_run.Measurements.Select((m, i) => (m.Id, i)), rows.Select(m => (m.Id, m.Position)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.MutateAsync(_run.Id, run => run));
    }

    /// <summary>Callback failure, cancellation and a failed batch leave the run empty and unlocked.</summary>
    [LocalPostgresFact]
    public async Task FailedMutations_RollBackAndReleaseAccess()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        await repository.AddAsync(_run);
        var first = FixtureReading(5);
        var second = FixtureReading(6);
        var failure = new InvalidOperationException("Callback failed");
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.MutateAsync<string>(_run.Id, run =>
            {
                run.AddMeasurement(first);
                throw failure;
            })));

        using var source = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.MutateAsync(_run.Id, run =>
        {
            run.AddMeasurement(first);
            source.Cancel();
            return first;
        }, source.Token));

        var broken = new PostgresTestRunRepository(new Factory(_connection, new DuplicatePosition()));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => broken.MutateAsync(_run.Id, run =>
        {
            run.AddMeasurement(first);
            run.AddMeasurement(second);
            return second;
        }));
        Assert.Equal("IX_measurements_test_run_id_position",
            Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
        var snapshot = await new GetTestRunService(repository).ExecuteAsync(_run.Id);
        Assert.NotNull(snapshot);
        Assert.Empty(snapshot.Measurements);
    }

    /// <summary>Independent writers serialize on the parent and the waiter reads the committed prefix.</summary>
    [LocalPostgresFact]
    public Task ConcurrentAppends_ObservePriorCommit() => ExerciseLockAsync(cancelWaiter: false);

    /// <summary>Canceling a blocked writer skips its callback without interrupting the lock owner.</summary>
    [LocalPostgresFact]
    public Task CanceledWait_SkipsCallback() => ExerciseLockAsync(cancelWaiter: true);

    private async Task ExerciseLockAsync(bool cancelWaiter)
    {
        // Each fixture owns a separate verified physical connection and its own cleanup identifiers.
        var peer = new PostgresTestRunRepositoryIntegrationTests();
        try
        {
            await peer.InitializeAsync();
            var owner = new PostgresTestRunRepository(new Factory(_connection));
            var writer = new PostgresTestRunRepository(new Factory(peer._connection));
            await owner.AddAsync(_run);
            await writer.AddAsync(peer._run);
            var first = FixtureReading(4);
            var second = FixtureReading(7);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var holding = Task.Run(() => owner.MutateAsync(_run.Id, run =>
            {
                run.AddMeasurement(first);
                entered.SetResult();
                release.Wait(timeout.Token);
                return first;
            }, timeout.Token));
            var calls = 0;
            Task<Measurement?>? pending = null;
            try
            {
                await entered.Task.WaitAsync(timeout.Token);
                // An unrelated parent must remain accessible while the first callback is paused.
                Assert.Equal(peer._run.DeviceId, await writer.MutateAsync(peer._run.Id,
                    run => run.DeviceId, timeout.Token));
                pending = writer.MutateAsync(_run.Id, run =>
                {
                    Interlocked.Increment(ref calls);
                    Assert.Equal(first.Id, Assert.Single(run.Measurements).Id);
                    run.AddMeasurement(second);
                    return second;
                }, waiting.Token);

                // The owner connection is idle inside the callback. Observe the actual server wait.
                await using var probe = new NpgsqlCommand(
                    "SELECT pg_backend_pid() = ANY(pg_blocking_pids(@pid))", _connection);
                probe.Parameters.AddWithValue("pid", peer._connection.ProcessID);
                while (await probe.ExecuteScalarAsync(timeout.Token) is not true)
                    Assert.False(pending.IsCompleted);

                Assert.Equal(0, Volatile.Read(ref calls));
                if (cancelWaiter)
                {
                    waiting.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(timeout.Token));
                    Assert.False(timeout.IsCancellationRequested);
                }
            }
            finally
            {
                release.Set();
                await holding;
                if (pending is not null && !pending.IsCanceled)
                    await pending;
            }

            Assert.Equal(cancelWaiter ? 0 : 1, calls);
            var stored = await owner.GetByIdAsync(_run.Id);
            Assert.NotNull(stored);
            Assert.Equal(_run.Measurements.Take(cancelWaiter ? 1 : 2).Select(m => m.Id),
                stored.Measurements.Select(m => m.Id));
        }
        finally
        {
            await peer.DisposeAsync();
        }
    }

    private Measurement FixtureReading(double value)
    {
        var reading = Voltage(value);
        _run.AddMeasurement(reading);
        return reading;
    }

    private sealed class RejectSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Snapshot reads must skip SaveChanges.");
    }

    private static Measurement Voltage(double value) => new("Voltage", value, "V", new MeasurementRange(4, 6));

    private sealed class LocalPostgresFactAttribute : FactAttribute
    {
        public LocalPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ClusterVariable)))
                Skip = "Set AITESTLAB_TEST_CLUSTER_ID to opt into local PostgreSQL checks.";
        }
    }

    private sealed class Factory(NpgsqlConnection connection, params IInterceptor[] interceptors)
        : IDbContextFactory<AiTestLabDbContext>
    {
        public AiTestLabDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AiTestLabDbContext>()
            .UseNpgsql(connection, options => options.MaxBatchSize(1))
            .AddInterceptors(interceptors).Options);
    }

    private sealed class DuplicatePosition : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            foreach (var entry in eventData.Context!.ChangeTracker.Entries<MeasurementRow>())
                entry.Entity.Position = 0;
            return new(result);
        }
    }

    private sealed class CancelAfterParent(CancellationTokenSource source) : DbCommandInterceptor
    {
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO test_runs", StringComparison.Ordinal))
                source.Cancel();
            return new(result);
        }
    }
}
