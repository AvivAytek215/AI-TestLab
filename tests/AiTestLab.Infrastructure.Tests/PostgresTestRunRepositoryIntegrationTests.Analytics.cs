using System.Data.Common;
using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

public sealed partial class PostgresTestRunRepositoryIntegrationTests
{
    /// <summary>Empty matches and runs without readings have no pass rate.</summary>
    [LocalPostgresFact]
    public async Task Analytics_EmptySetsAndUnmeasuredRuns()
    {
        var reader = new PostgresTestRunAnalyticsReader(new Factory(_connection, new RejectSave()));
        var query = new TestRunAnalyticsQuery(_run.DeviceId);
        var none = new TestRunAnalyticsResult(0, 0, 0, 0, 0, null);
        await using var context = new Factory(_connection).CreateDbContext();
        if (!await context.TestRuns.AnyAsync())
            Assert.Equal(none, await reader.ReadAsync(new()));
        Assert.Equal(none, await reader.ReadAsync(query));

        await AddHistoryRunsAsync([new(_run.DeviceId, _run.StartedAt), new(_run.DeviceId, _run.StartedAt)]);
        Assert.Equal(new TestRunAnalyticsResult(2, 0, 0, 2, 0, null), await reader.ReadAsync(query));
    }

    /// <summary>Each run contributes once even when several readings fail or touch inclusive limits.</summary>
    [LocalPostgresFact]
    public async Task Analytics_ClassifiesRunsAndPreservesUnroundedRate()
    {
        var target = _run.DeviceId + "-O'Brien";
        var start = _run.StartedAt;
        var end = start.AddTicks(2).ToOffset(TimeSpan.FromHours(5));
        var passing = new TestRun(target, start);
        passing.AddMeasurement(Voltage(4));
        passing.AddMeasurement(Voltage(6));
        var below = new TestRun(target, start.AddTicks(1));
        below.AddMeasurement(Voltage(3));
        below.AddMeasurement(Voltage(2));
        var above = new TestRun(target, end);
        above.AddMeasurement(Voltage(5));
        above.AddMeasurement(Voltage(7));
        await AddHistoryRunsAsync([passing, below, above, new(target, end),
            new(target, start.AddTicks(-1)), new(target, end.AddTicks(1)),
            new(target.ToUpperInvariant(), start), new(target + "-extra", end)]);

        var reader = new PostgresTestRunAnalyticsReader(new Factory(_connection));
        var query = new TestRunAnalyticsQuery(target, start.ToUniversalTime(), end.ToUniversalTime());
        var mixed = await reader.ReadAsync(query);
        Assert.Equal(new TestRunAnalyticsResult(4, 1, 2, 1, 3, 1d / 3 * 100d), mixed);
        Assert.Equal(mixed.TotalRuns, mixed.SuccessfulRuns + mixed.FailedRuns + mixed.RunsWithoutMeasurements);
        Assert.Equal(mixed.RunsWithMeasurements, mixed.SuccessfulRuns + mixed.FailedRuns);

        var onlyPassing = await reader.ReadAsync(query with { StartedAtTo = start });
        Assert.Equal(new TestRunAnalyticsResult(1, 1, 0, 0, 1, 100d), onlyPassing);
        var onlyFailing = await reader.ReadAsync(new(target, below.StartedAt, below.StartedAt));
        Assert.Equal(new TestRunAnalyticsResult(1, 0, 1, 0, 1, 0d), onlyFailing);
        Assert.Equal(5L, (await reader.ReadAsync(query with { StartedAtFrom = null })).TotalRuns);
        Assert.Equal(5L, (await reader.ReadAsync(query with { StartedAtTo = null })).TotalRuns);
    }

    /// <summary>A commit after statement execution changes the next read without changing the pending result.</summary>
    [LocalPostgresFact]
    public async Task Analytics_UsesOneSnapshotAndSeesLaterCommits()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        _run.AddMeasurement(Voltage(5));
        await repository.AddAsync(_run);
        var query = new TestRunAnalyticsQuery(_run.DeviceId);
        var peer = new PostgresTestRunRepositoryIntegrationTests();
        try
        {
            await peer.InitializeAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var writer = new PostgresTestRunRepository(new Factory(peer._connection));
            var failing = FixtureReading(7);
            var probe = new AfterAnalyticsQuery(async () =>
            {
                var added = await writer.MutateAsync(_run.Id, run =>
                {
                    run.AddMeasurement(failing);
                    return failing;
                }, timeout.Token);
                Assert.Same(failing, added);
            });
            var reader = new PostgresTestRunAnalyticsReader(new Factory(_connection, probe, new RejectSave()));
            var first = await reader.ReadAsync(query, timeout.Token);
            Assert.Equal(1, probe.Reads);
            Assert.Equal(new TestRunAnalyticsResult(1, 1, 0, 0, 1, 100d), first);

            var fresh = new PostgresTestRunAnalyticsReader(new Factory(_connection));
            Assert.Equal(new TestRunAnalyticsResult(1, 0, 1, 0, 1, 0d), await fresh.ReadAsync(query, timeout.Token));
            var stored = await repository.GetByIdAsync(_run.Id, timeout.Token);
            Assert.NotNull(stored);
            Assert.Equal(_run.Measurements.Select(m => m.Id), stored.Measurements.Select(m => m.Id));
        }
        finally
        {
            await peer.DisposeAsync();
        }
    }

    /// <summary>Cancellation before execution and during result consumption leaves the connection reusable.</summary>
    [LocalPostgresFact]
    public async Task Analytics_CancellationReleasesReader()
    {
        using var source = new CancellationTokenSource();
        var probe = new AfterAnalyticsQuery(source.CancelAsync);
        var reader = new PostgresTestRunAnalyticsReader(new Factory(_connection, probe));
        var query = new TestRunAnalyticsQuery(_run.DeviceId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(query, new(true)));
        Assert.Equal(0, probe.Reads);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(query, source.Token));
        Assert.Equal(1, probe.Reads);
        var fresh = new PostgresTestRunAnalyticsReader(new Factory(_connection));
        Assert.Equal(0L, (await fresh.ReadAsync(query)).TotalRuns);
    }

    private sealed class AfterAnalyticsQuery(Func<Task> action) : DbCommandInterceptor
    {
        internal int Reads { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Reads++;
            Assert.Null(command.Transaction);
            Assert.Contains("count(*)", command.CommandText);
            Assert.DoesNotContain("FOR UPDATE", command.CommandText);
            Assert.Equal(5, result.FieldCount);
            await action();
            return result;
        }
    }
}
