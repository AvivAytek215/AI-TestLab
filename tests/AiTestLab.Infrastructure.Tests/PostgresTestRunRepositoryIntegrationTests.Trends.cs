using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

public sealed partial class PostgresTestRunRepositoryIntegrationTests
{
    /// <summary>Filters retain both endpoints and distinguish devices without counting readings twice.</summary>
    [LocalPostgresFact]
    public async Task Trends_FiltersTicksAndReturnsSparseDailyCounts()
    {
        var reader = new PostgresTestRunTrendsReader(new Factory(_connection, new RejectSave()));
        await using var context = new Factory(_connection).CreateDbContext();
        if (!await context.TestRuns.AnyAsync())
            Assert.Empty((await reader.ReadAsync(new())).Buckets);

        var device = _run.DeviceId + "-O'Brien";
        var day = new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var end = day.AddDays(9);
        var query = new TestRunTrendsQuery(device, day, end);
        Assert.Empty((await reader.ReadAsync(query)).Buckets);
        var passing = new TestRun(device, day.ToOffset(TimeSpan.FromHours(-5)));
        passing.AddMeasurement(Voltage(4));
        passing.AddMeasurement(Voltage(6));
        var below = new TestRun(device, day.ToOffset(TimeSpan.FromHours(4)));
        below.AddMeasurement(Voltage(3));
        below.AddMeasurement(Voltage(2));
        var above = new TestRun(device, day.AddTicks(1));
        above.AddMeasurement(Voltage(5));
        above.AddMeasurement(Voltage(7));
        await AddHistoryRunsAsync([new(device, end), above, below, passing, new(device, day),
            new(device.ToUpperInvariant(), day), new(device + "-extra", day),
            new(device, day.AddTicks(-1)), new(device, end.AddTicks(1))]);

        var result = await reader.ReadAsync(query);
        Assert.Collection(result.Buckets,
            b => Assert.Equal(new TestRunTrendBucket(day, 4, 1, 2, 1, 3, 1d / 3 * 100d), b),
            b => Assert.Equal(new TestRunTrendBucket(end, 1, 0, 0, 1, 0, null), b));
    }

    /// <summary>Both providers agree at calendar transitions, including the full .NET tick range.</summary>
    [LocalPostgresFact]
    public async Task Trends_MatchesInMemoryAcrossUtcBoundaries()
    {
        var memory = new InMemoryTestRunRepository();
        var expectedReader = new InMemoryTestRunTrendsReader(memory);
        var actualReader = new PostgresTestRunTrendsReader(new Factory(_connection));
        var monday = new DateTimeOffset(2021, 1, 4, 0, 0, 0, TimeSpan.Zero);
        var year = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var march = year.AddMonths(2);
        DateTimeOffset[] instants = [DateTimeOffset.MaxValue, march, march.AddTicks(-1),
            year, year.AddTicks(-1), monday.ToOffset(TimeSpan.FromHours(-4)),
            monday.AddTicks(-1).ToOffset(TimeSpan.FromHours(5)), DateTimeOffset.MinValue];
        var runs = instants.Select(time => new TestRun(_run.DeviceId, time)).ToArray();
        runs[1].AddMeasurement(Voltage(5));
        runs[2].AddMeasurement(Voltage(8));
        await AddHistoryRunsAsync(runs);
        foreach (var run in runs)
            await memory.AddAsync(run);

        foreach (var period in Enum.GetValues<TestRunTrendGranularity>())
        {
            var query = new TestRunTrendsQuery(_run.DeviceId, Granularity: period);
            var expected = await expectedReader.ReadAsync(query);
            var actual = await actualReader.ReadAsync(query);
            Assert.Equal(period, actual.Granularity);
            Assert.Equal<TestRunTrendBucket>(expected.Buckets, actual.Buckets);
            Assert.All(actual.Buckets, b => Assert.Equal(TimeSpan.Zero, b.BucketStartUtc.Offset));
        }
    }

    /// <summary>A concurrent append after statement execution affects only the next request.</summary>
    [LocalPostgresFact]
    public async Task Trends_UsesOneSnapshotAndSeesCommittedAppend()
    {
        _run.AddMeasurement(Voltage(5));
        await new PostgresTestRunRepository(new Factory(_connection)).AddAsync(_run);
        var query = new TestRunTrendsQuery(_run.DeviceId);
        var peer = new PostgresTestRunRepositoryIntegrationTests();
        try
        {
            await peer.InitializeAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var writer = new PostgresTestRunRepository(new Factory(peer._connection));
            var failing = FixtureReading(7);
            var probe = new AfterAnalyticsQuery(async () =>
            {
                await writer.MutateAsync(_run.Id, run =>
                {
                    run.AddMeasurement(failing);
                    return failing;
                }, timeout.Token);
            });
            var reader = new PostgresTestRunTrendsReader(new Factory(_connection, probe, new RejectSave()));
            var before = await reader.ReadAsync(query, timeout.Token);
            Assert.Equal(1, probe.Reads);
            Assert.Equal(1L, Assert.Single(before.Buckets).SuccessfulRuns);
            var fresh = new PostgresTestRunTrendsReader(new Factory(_connection));
            var after = await fresh.ReadAsync(query, timeout.Token);
            Assert.Equal(1L, Assert.Single(after.Buckets).FailedRuns);
        }
        finally
        {
            await peer.DisposeAsync();
        }
    }

    /// <summary>Cancellation before and during a read leaves the fixture connection usable.</summary>
    [LocalPostgresFact]
    public async Task Trends_CancellationReleasesReader()
    {
        using var source = new CancellationTokenSource();
        var probe = new AfterAnalyticsQuery(source.CancelAsync);
        var reader = new PostgresTestRunTrendsReader(new Factory(_connection, probe));
        var query = new TestRunTrendsQuery(_run.DeviceId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(query, new(true)));
        Assert.Equal(0, probe.Reads);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(query, source.Token));
        Assert.Equal(1, probe.Reads);
        var fresh = new PostgresTestRunTrendsReader(new Factory(_connection));
        Assert.Empty((await fresh.ReadAsync(query)).Buckets);
    }
}
