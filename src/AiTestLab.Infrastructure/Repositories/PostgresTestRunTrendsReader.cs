using System.Collections.Immutable;
using AiTestLab.Application.Abstractions;
using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Groups matching PostgreSQL runs into populated UTC periods in one statement snapshot.</summary>
public sealed class PostgresTestRunTrendsReader : ITestRunTrendsReader
{
    private readonly IDbContextFactory<AiTestLabDbContext> _factory;

    // Nonnegative .NET ticks yield at most 3,652,058 whole days. Only the quotient is cast to integer.
    // PostgreSQL date arithmetic uses neither fractional seconds nor the session time zone.
    private const string TrendsSql = """
        WITH matching AS (
            SELECT id, DATE '0001-01-01' + (started_at_utc_ticks / 864000000000)::integer AS utc_day
            FROM test_runs
            WHERE ({0}::text IS NULL OR device_id COLLATE "C" = {0}::text)
              AND ({1}::bigint IS NULL OR started_at_utc_ticks >= {1}::bigint)
              AND ({2}::bigint IS NULL OR started_at_utc_ticks <= {2}::bigint)
        ), counts AS (
            SELECT CASE {3}::text
                       WHEN 'Day' THEN utc_day
                       WHEN 'Week' THEN utc_day - (EXTRACT(ISODOW FROM utc_day)::integer - 1)
                       WHEN 'Month' THEN utc_day - (EXTRACT(DAY FROM utc_day)::integer - 1)
                   END AS bucket,
                   count(*) AS total,
                   count(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM measurements m WHERE m.test_run_id = r.id
                   )) AS measured,
                   count(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM measurements m WHERE m.test_run_id = r.id
                         AND (m.value < m.allowed_min OR m.value > m.allowed_max)
                   )) AS failed
            FROM matching r
            GROUP BY bucket
        )
        SELECT bucket AS "Start", total AS "Total", measured AS "Measured",
               measured - failed AS "Successful", failed AS "Failed"
        FROM counts ORDER BY bucket
        """;

    /// <summary>Uses a fresh context from the supplied factory for each trends request.</summary>
    /// <exception cref="ArgumentNullException">The factory is null.</exception>
    public PostgresTestRunTrendsReader(IDbContextFactory<AiTestLabDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <inheritdoc />
    /// <remarks>Each request may observe newer commits. Only bucket summaries are buffered.</remarks>
    public async Task<TestRunTrendsResult> ReadAsync(
        TestRunTrendsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(query.Granularity))
            throw new ArgumentOutOfRangeException(nameof(query.Granularity));

        await using var context = await _factory.CreateDbContextAsync(cancellationToken);
        var rows = await context.Database.SqlQueryRaw<Counts>(TrendsSql,
            query.DeviceId!, query.StartedAtFrom?.UtcTicks!, query.StartedAtTo?.UtcTicks!,
            query.Granularity.ToString()).ToListAsync(cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        var buckets = ImmutableArray.CreateBuilder<TestRunTrendBucket>(rows.Count);
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = new DateTimeOffset(row.Start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            double? rate = row.Measured == 0 ? null : (double)row.Successful / row.Measured * 100d;
            buckets.Add(new(start, row.Total, row.Successful, row.Failed,
                row.Total - row.Measured, row.Measured, rate));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(query.Granularity, buckets.MoveToImmutable());
    }

    private sealed record Counts(DateOnly Start, long Total, long Measured, long Successful, long Failed);
}
