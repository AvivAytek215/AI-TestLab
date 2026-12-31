using System.Data.Common;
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
public sealed class PostgresTestRunRepositoryIntegrationTests : IAsyncLifetime
{
    private const string ClusterVariable = "AITESTLAB_TEST_CLUSTER_ID";
    private readonly TestRun _run = new($"repository-test-{Guid.NewGuid():N}",
        DateTimeOffset.UnixEpoch.AddTicks(7).ToOffset(TimeSpan.FromMinutes(-210)));
    private readonly NpgsqlConnection _connection = new();
    private bool _verified;

    /// <summary>Checks the local server identity on the same open connection used by every context.</summary>
    public async Task InitializeAsync()
    {
        var file = Environment.GetEnvironmentVariable("AITESTLAB_PG_PASSWORD_FILE")
            ?? throw new InvalidOperationException("Set the local Compose password file path.");
        _connection.ConnectionString = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 55432, Database = "aitestlab_dev", Username = "aitestlab_local",
            Password = (await File.ReadAllTextAsync(file)).Trim(), Pooling = false, Enlist = false
        }.ConnectionString;
        await _connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT system_identifier::text FROM pg_control_system() WHERE current_database() = 'aitestlab_dev'",
            _connection);
        Assert.Equal(Environment.GetEnvironmentVariable(ClusterVariable), (string?)await command.ExecuteScalarAsync());
        _verified = true;
    }

    /// <summary>Deletes only the committed fixture and its own readings, in one transaction.</summary>
    public async Task DisposeAsync()
    {
        await using var connection = _connection;
        if (!_verified)
            return;

        await using var context = new Factory(connection).CreateDbContext();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var fixture = context.TestRuns.Where(row => row.Id == _run.Id && row.DeviceId == _run.DeviceId);
        if (!await fixture.AnyAsync())
            return;

        var ids = _run.Measurements.Select(item => item.Id).ToArray();
        await context.Measurements.Where(item => item.TestRunId == _run.Id && ids.Contains(item.Id))
            .ExecuteDeleteAsync();
        Assert.Equal(1, await fixture.ExecuteDeleteAsync());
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
