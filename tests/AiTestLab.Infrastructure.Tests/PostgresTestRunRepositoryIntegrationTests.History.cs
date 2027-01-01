using System.Data;
using System.Data.Common;
using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

public sealed partial class PostgresTestRunRepositoryIntegrationTests
{
    /// <summary>Empty matches and pages beyond the end retain the requested metadata and full count.</summary>
    [LocalPostgresFact]
    public async Task History_EmptyMatchesAndExtremePages()
    {
        var reader = new PostgresTestRunHistoryReader(new Factory(_connection));
        await using var context = new Factory(_connection).CreateDbContext();
        var baseline = await context.TestRuns.LongCountAsync();
        var all = await reader.ReadAsync(new());
        Assert.Equal(baseline, all.TotalCount);
        Assert.Equal(Math.Min(25L, baseline), all.Items.Length);
        var query = new TestRunHistoryQuery(_run.DeviceId);
        var empty = await reader.ReadAsync(query);
        Assert.True(empty.Items.IsEmpty);
        Assert.Equal((1, 25, 0L), (empty.PageNumber, empty.PageSize, empty.TotalCount));

        await new PostgresTestRunRepository(new Factory(_connection)).AddAsync(_run);
        foreach (var number in new[] { 2, int.MaxValue })
        {
            var page = await reader.ReadAsync(query with { PageNumber = number, PageSize = 100 });
            Assert.True(page.Items.IsEmpty);
            Assert.Equal((number, 100, 1L), (page.PageNumber, page.PageSize, page.TotalCount));
        }
    }

    /// <summary>Exact device equality, inclusive tick bounds and Domain status survive SQL projection.</summary>
    [LocalPostgresFact]
    public async Task History_FiltersAndProjectsStatuses()
    {
        var device = _run.DeviceId + "-O'Brien";
        var start = _run.StartedAt;
        var end = start.AddTicks(2).ToOffset(TimeSpan.FromHours(-8));
        var empty = new TestRun(device, start);
        var passing = new TestRun(device, start.AddTicks(1).ToOffset(TimeSpan.FromHours(5)));
        passing.AddMeasurement(Voltage(4));
        passing.AddMeasurement(Voltage(6));
        var failing = new TestRun(device, end);
        failing.AddMeasurement(Voltage(5));
        failing.AddMeasurement(Voltage(7));
        var low = new TestRun(device, start.AddTicks(-1));
        low.AddMeasurement(Voltage(3));
        var high = new TestRun(device, end.AddTicks(1));
        await AddHistoryRunsAsync([empty, passing, failing, low, high,
            new(device.ToUpperInvariant(), start), new(device + "-extra", end)]);
        var reader = new PostgresTestRunHistoryReader(new Factory(_connection));
        var page = await reader.ReadAsync(new(device, start.ToUniversalTime(), end.ToUniversalTime()));
        Assert.Equal(3L, page.TotalCount);
        Assert.Collection(page.Items, item => AssertSummary(failing, item),
            item => AssertSummary(passing, item), item => AssertSummary(empty, item));
        var upper = await reader.ReadAsync(new(device, StartedAtTo: start.AddTicks(-1)));
        AssertSummary(low, Assert.Single(upper.Items));
        AssertSummary(high, Assert.Single((await reader.ReadAsync(new(device, end.AddTicks(1)))).Items));
        var unrestricted = await reader.ReadAsync(new(StartedAtFrom: start, StartedAtTo: end));
        Assert.True(unrestricted.TotalCount >= 5);
    }

    /// <summary>Canonical UUID order matches unsigned Guid fields across byte and sign boundaries.</summary>
    [LocalPostgresFact]
    public async Task History_UuidOrderMatchesGuidCompareToAcrossPages()
    {
        var suffix = Guid.NewGuid().ToString("N")[20..];
        var prefixes = new[]
        {
            "80000000-0000-0000-0000", "7fffffff-0000-0000-0000",
            "00000100-0000-0000-0000", "000000ff-0000-0000-0000",
            "00000001-8000-0000-0000", "00000001-7fff-0000-0000",
            "00000001-0001-8000-0000", "00000001-0001-7fff-0000",
            "00000001-0001-0001-00ff", "00000001-0001-0001-0100"
        };
        var runs = prefixes.Select((prefix, i) => TestRun.Restore(Guid.Parse($"{prefix}-{suffix}"),
            _run.DeviceId, _run.StartedAt.ToOffset(TimeSpan.FromHours(i)))).ToArray();
        await AddHistoryRunsAsync(runs);
        var reader = new PostgresTestRunHistoryReader(new Factory(_connection));
        var actual = new List<Guid>();
        for (var number = 1; number <= 4; number++)
        {
            var page = await reader.ReadAsync(new(_run.DeviceId, PageNumber: number, PageSize: 3));
            Assert.Equal(runs.LongLength, page.TotalCount);
            Assert.Equal(number == 4 ? 1 : 3, page.Items.Length);
            actual.AddRange(page.Items.Select(item => item.Id));
        }
        Assert.Equal(runs.Select(run => run.Id).Order(), actual);
    }

    /// <summary>A separate committed insert between count and page becomes visible only to the next request.</summary>
    [LocalPostgresFact]
    public async Task History_ReadOnlySnapshotExcludesInterveningCommit()
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        await repository.AddAsync(_run);
        var peer = new PostgresTestRunRepositoryIntegrationTests
        {
            _run = new TestRun(_run.DeviceId, _run.StartedAt.AddTicks(1))
        };
        try
        {
            await peer.InitializeAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var writer = new PostgresTestRunRepository(new Factory(peer._connection));
            var probe = new BeforePage(() => writer.AddAsync(peer._run, timeout.Token));
            var reader = new PostgresTestRunHistoryReader(new Factory(_connection, probe, new RejectSave()));
            var query = new TestRunHistoryQuery(_run.DeviceId);
            var page = await reader.ReadAsync(query, timeout.Token);
            Assert.Equal(2, probe.Reads);
            Assert.Equal(1L, page.TotalCount);
            AssertSummary(_run, Assert.Single(page.Items));
            var fresh = await new PostgresTestRunHistoryReader(new Factory(_connection)).ReadAsync(query, timeout.Token);
            Assert.Equal(2L, fresh.TotalCount);
            AssertSummary(peer._run, fresh.Items[0]);
        }
        finally
        {
            await peer.DisposeAsync();
        }
    }

    /// <summary>Cancellation before and during a page read releases the transaction for subsequent requests.</summary>
    [LocalPostgresFact]
    public async Task History_CancellationReleasesSnapshot()
    {
        await new PostgresTestRunRepository(new Factory(_connection)).AddAsync(_run);
        using var source = new CancellationTokenSource();
        var probe = new BeforePage(() => source.CancelAsync());
        var reader = new PostgresTestRunHistoryReader(new Factory(_connection, probe));
        var query = new TestRunHistoryQuery(_run.DeviceId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(query, new(true)));
        Assert.Equal(0, probe.Reads);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(query, source.Token));
        Assert.Equal(2, probe.Reads);
        var fresh = await new PostgresTestRunHistoryReader(new Factory(_connection)).ReadAsync(query);
        AssertSummary(_run, Assert.Single(fresh.Items));
    }

    private static void AssertSummary(TestRun expected, TestRunHistoryItem item)
    {
        Assert.Equal(expected.Id, item.Id);
        Assert.Equal(expected.DeviceId, item.DeviceId);
        Assert.True(expected.StartedAt.EqualsExact(item.StartedAt));
        Assert.Equal(expected.HasMeasurements, item.HasMeasurements);
        Assert.Equal(expected.IsSuccessful, item.IsSuccessful);
    }

    private async Task AddHistoryRunsAsync(IEnumerable<TestRun> runs)
    {
        var repository = new PostgresTestRunRepository(new Factory(_connection));
        foreach (var run in runs)
        {
            _additionalRuns.Add(run);
            await repository.AddAsync(run);
        }
    }

    private sealed class BeforePage(Func<Task> action) : DbCommandInterceptor
    {
        public override InterceptionResult DataReaderDisposing(DbCommand command,
            DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            Assert.Empty(eventData.Context!.ChangeTracker.Entries());
            return result;
        }

        internal int Reads { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal(IsolationLevel.RepeatableRead, command.Transaction!.IsolationLevel);
            Assert.Empty(eventData.Context!.ChangeTracker.Entries());
            if (++Reads == 2)
            {
                await using var check = new NpgsqlCommand("SHOW transaction_read_only", (NpgsqlConnection)command.Connection!);
                Assert.Equal("on", await check.ExecuteScalarAsync(cancellationToken));
                Assert.Contains("NOT EXISTS", command.CommandText);
                Assert.DoesNotContain("FOR UPDATE", command.CommandText);
                await action();
            }
            return result;
        }
    }
}
