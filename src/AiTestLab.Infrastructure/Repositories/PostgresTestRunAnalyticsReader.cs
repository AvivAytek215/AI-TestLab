using AiTestLab.Application.Abstractions;
using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Aggregates matching PostgreSQL runs in a single read-only statement.</summary>
public sealed class PostgresTestRunAnalyticsReader : ITestRunAnalyticsReader
{
    private readonly IDbContextFactory<AiTestLabDbContext> _factory;

    // Each failed run is measured. Subtracting the counts avoids repeating either existence check.
    private const string AnalyticsSql = """
        WITH counts AS (
            SELECT count(*) AS total,
                   count(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM measurements m WHERE m.test_run_id = r.id
                   )) AS measured,
                   count(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM measurements m WHERE m.test_run_id = r.id
                         AND (m.value < m.allowed_min OR m.value > m.allowed_max)
                   )) AS failed
            FROM test_runs r
            WHERE ({0}::text IS NULL OR r.device_id COLLATE "C" = {0}::text)
              AND ({1}::bigint IS NULL OR r.started_at_utc_ticks >= {1}::bigint)
              AND ({2}::bigint IS NULL OR r.started_at_utc_ticks <= {2}::bigint)
        )
        SELECT total AS "TotalRuns", measured - failed AS "SuccessfulRuns", failed AS "FailedRuns",
               total - measured AS "RunsWithoutMeasurements", measured AS "RunsWithMeasurements"
        FROM counts
        """;

    /// <summary>Initializes the reader with a factory for operation-local contexts.</summary>
    /// <exception cref="ArgumentNullException">The factory is null.</exception>
    public PostgresTestRunAnalyticsReader(IDbContextFactory<AiTestLabDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <inheritdoc />
    /// <remarks>All counts share a statement snapshot. Later requests can observe newer commits.</remarks>
    public async Task<TestRunAnalyticsResult> ReadAsync(
        TestRunAnalyticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = await _factory.CreateDbContextAsync(cancellationToken);
        var counts = await context.Database.SqlQueryRaw<Counts>(AnalyticsSql,
            query.DeviceId!, query.StartedAtFrom?.UtcTicks!, query.StartedAtTo?.UtcTicks!)
            .SingleAsync(cancellationToken);

        // A buffered summary can be consumed without another cancellable database read.
        cancellationToken.ThrowIfCancellationRequested();
        double? passRate = counts.RunsWithMeasurements == 0
            ? null
            : (double)counts.SuccessfulRuns / counts.RunsWithMeasurements * 100d;
        return new(counts.TotalRuns, counts.SuccessfulRuns, counts.FailedRuns,
            counts.RunsWithoutMeasurements, counts.RunsWithMeasurements, passRate);
    }

    private sealed record Counts(long TotalRuns, long SuccessfulRuns, long FailedRuns,
        long RunsWithoutMeasurements, long RunsWithMeasurements);
}
