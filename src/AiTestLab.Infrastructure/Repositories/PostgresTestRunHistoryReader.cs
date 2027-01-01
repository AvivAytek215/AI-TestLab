using System.Collections.Immutable;
using System.Data;
using AiTestLab.Application.Abstractions;
using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Reads a page of PostgreSQL run summaries and its total from one read-only snapshot.</summary>
public sealed class PostgresTestRunHistoryReader : ITestRunHistoryReader
{
    private readonly IDbContextFactory<AiTestLabDbContext> _factory;

    // SqlQueryRaw binds the numbered placeholders as parameters. Explicit casts also type null filters.
    private const string Filter = """
        FROM test_runs
        WHERE ({0}::text IS NULL OR device_id COLLATE "C" = {0}::text)
          AND ({1}::bigint IS NULL OR started_at_utc_ticks >= {1}::bigint)
          AND ({2}::bigint IS NULL OR started_at_utc_ticks <= {2}::bigint)
        """;

    // PostgreSQL uuid compares canonical bytes, matching Guid.CompareTo's unsigned field order.
    // Use a bigint OFFSET because LINQ Skip accepts only Int32.
    private const string PageSql = $$"""
        WITH page AS MATERIALIZED (
            SELECT r.*, EXISTS (SELECT 1 FROM measurements m WHERE m.test_run_id = r.id) AS has_readings
            FROM (
                SELECT id, device_id, started_at_utc_ticks, started_at_offset_minutes
                {{Filter}}
                ORDER BY started_at_utc_ticks DESC, id ASC
                LIMIT {3} OFFSET {4}
            ) r
        )
        SELECT p.id AS "Id", p.device_id AS "DeviceId", p.started_at_utc_ticks AS "Ticks",
               p.started_at_offset_minutes AS "OffsetMinutes", p.has_readings AS "HasMeasurements",
               p.has_readings AND NOT EXISTS (
                   SELECT 1 FROM measurements m WHERE m.test_run_id = p.id
                     AND (m.value < m.allowed_min OR m.value > m.allowed_max)
               ) AS "IsSuccessful"
        FROM page p
        ORDER BY p.started_at_utc_ticks DESC, p.id ASC
        """;

    /// <summary>Initializes the reader with a factory for operation-local contexts.</summary>
    /// <exception cref="ArgumentNullException">The factory is null.</exception>
    public PostgresTestRunHistoryReader(IDbContextFactory<AiTestLabDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <inheritdoc />
    /// <remarks>Separate page requests can observe different commits.</remarks>
    public async Task<TestRunHistoryPage> ReadAsync(TestRunHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var skip = checked(((long)query.PageNumber - 1) * query.PageSize);
        object[] filters = [query.DeviceId!, query.StartedAtFrom?.UtcTicks!, query.StartedAtTo?.UtcTicks!];

        await using var context = await _factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);

        var total = await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" " + Filter, filters)
            .SingleAsync(cancellationToken);
        ImmutableArray<TestRunHistoryItem> items = [];
        if (skip < total)
        {
            var rows = await context.Database.SqlQueryRaw<Summary>(PageSql, [.. filters, query.PageSize, skip])
                .ToListAsync(cancellationToken);
            items = [.. rows.Select(row => new TestRunHistoryItem(row.Id, row.DeviceId,
                new DateTimeOffset(row.Ticks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(row.OffsetMinutes)),
                row.HasMeasurements, row.IsSuccessful))];
        }

        await transaction.CommitAsync(cancellationToken);
        return new(items, query.PageNumber, query.PageSize, total);
    }

    private sealed record Summary(Guid Id, string DeviceId, long Ticks, short OffsetMinutes,
        bool HasMeasurements, bool IsSuccessful);
}
