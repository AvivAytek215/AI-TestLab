namespace AiTestLab.Application.Abstractions;

/// <summary>Aggregates all matching runs in storage without retrieving history pages.</summary>
public interface ITestRunAnalyticsReader
{
    /// <summary>Classifies each matching run once and calculates the pass rate over measured runs.</summary>
    /// <param name="query">Validated filters with a trimmed device ID and inclusive UTC bounds.</param>
    /// <param name="cancellationToken">Cancels the storage operation.</param>
    /// <returns>Aggregate counts and a nullable percentage for the entire matching set.</returns>
    Task<TestRunAnalyticsResult> ReadAsync(TestRunAnalyticsQuery query, CancellationToken cancellationToken = default);
}

/// <summary>Filters runs for analytics. Null filters impose no restriction.</summary>
/// <param name="DeviceId">An exact ordinal, case-sensitive match after trimming surrounding whitespace.</param>
/// <param name="StartedAtFrom">Inclusive lower bound on the start instant.</param>
/// <param name="StartedAtTo">Inclusive upper bound on the start instant.</param>
public sealed record TestRunAnalyticsQuery(
    string? DeviceId = null,
    DateTimeOffset? StartedAtFrom = null,
    DateTimeOffset? StartedAtTo = null);

/// <summary>Summarizes all matching runs, giving each measured run equal weight.</summary>
/// <param name="TotalRuns">SuccessfulRuns + FailedRuns + RunsWithoutMeasurements.</param>
/// <param name="SuccessfulRuns">Runs with at least one reading and all readings within their inclusive limits.</param>
/// <param name="FailedRuns">Runs with at least one reading outside its inclusive limits.</param>
/// <param name="RunsWithoutMeasurements">Empty runs, which neither pass nor fail.</param>
/// <param name="RunsWithMeasurements">SuccessfulRuns + FailedRuns.</param>
/// <param name="PassRatePercentage">
/// Null when RunsWithMeasurements is zero. Otherwise compute (double)SuccessfulRuns / RunsWithMeasurements * 100d
/// in that order, with no explicit rounding. Round only for display.
/// </param>
public sealed record TestRunAnalyticsResult(
    long TotalRuns,
    long SuccessfulRuns,
    long FailedRuns,
    long RunsWithoutMeasurements,
    long RunsWithMeasurements,
    double? PassRatePercentage);
