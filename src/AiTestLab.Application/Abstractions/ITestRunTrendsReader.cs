using System.Collections.Immutable;

namespace AiTestLab.Application.Abstractions;

/// <summary>Defines calendar periods beginning at midnight UTC.</summary>
public enum TestRunTrendGranularity
{
    /// <summary>Each calendar day.</summary>
    Day,
    /// <summary>Each week starting on Monday.</summary>
    Week,
    /// <summary>Each month starting on its first day.</summary>
    Month
}

/// <summary>Requests all matching runs grouped by UTC period. Null filters are unrestricted.</summary>
/// <param name="DeviceId">Exact ordinal, case-sensitive identifier after trimming.</param>
/// <param name="StartedAtFrom">Inclusive lower bound on the start instant.</param>
/// <param name="StartedAtTo">Inclusive upper bound on the start instant.</param>
/// <param name="Granularity">Calendar period used for grouping, daily by default.</param>
public sealed record TestRunTrendsQuery(
    string? DeviceId = null,
    DateTimeOffset? StartedAtFrom = null,
    DateTimeOffset? StartedAtTo = null,
    TestRunTrendGranularity Granularity = TestRunTrendGranularity.Day);

/// <summary>Summarizes a period containing at least one matching run.</summary>
/// <param name="BucketStartUtc">Period start at midnight with zero offset, even for a partial period.</param>
/// <param name="TotalRuns">RunsWithMeasurements + RunsWithoutMeasurements.</param>
/// <param name="SuccessfulRuns">Measured runs with all readings within inclusive limits.</param>
/// <param name="FailedRuns">Runs with at least one reading outside its inclusive limits.</param>
/// <param name="RunsWithoutMeasurements">Runs that neither pass nor fail because they have no readings.</param>
/// <param name="RunsWithMeasurements">SuccessfulRuns + FailedRuns.</param>
/// <param name="PassRatePercentage">Null for zero measured runs. Otherwise compute
/// (double)SuccessfulRuns / RunsWithMeasurements * 100d without explicit rounding.</param>
public sealed record TestRunTrendBucket(
    DateTimeOffset BucketStartUtc,
    long TotalRuns,
    long SuccessfulRuns,
    long FailedRuns,
    long RunsWithoutMeasurements,
    long RunsWithMeasurements,
    double? PassRatePercentage);

/// <summary>Contains the selected granularity and only populated buckets in ascending UTC order.</summary>
/// <remarks>No matches yield an empty array. Unbounded queries may return many buckets.</remarks>
public sealed record TestRunTrendsResult(
    TestRunTrendGranularity Granularity, ImmutableArray<TestRunTrendBucket> Buckets);

/// <summary>Filters, groups and aggregates matching runs in storage without paging through history.</summary>
public interface ITestRunTrendsReader
{
    /// <summary>Assigns each match once using its UTC start instant, from bucket start inclusive
    /// to the next start exclusive, regardless of the original local date.</summary>
    /// <param name="query">Validated granularity, trimmed device filter and inclusive UTC bounds.</param>
    /// <param name="cancellationToken">Cancels the storage operation.</param>
    /// <returns>The sparse chronological series for all matching runs.</returns>
    Task<TestRunTrendsResult> ReadAsync(TestRunTrendsQuery query, CancellationToken cancellationToken = default);
}
