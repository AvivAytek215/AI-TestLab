using System.Collections.Immutable;

namespace AiTestLab.Api.Contracts;

/// <summary>Populated UTC buckets in ascending order, with granularity named Day, Week or Month.</summary>
public sealed record TestRunTrendsResponse(
    string Granularity, ImmutableArray<TestRunTrendBucketResponse> Buckets);

/// <summary>Run counts for one UTC period. The unrounded pass rate is null without measured runs.</summary>
public sealed record TestRunTrendBucketResponse(
    DateTimeOffset BucketStartUtc,
    long TotalRuns,
    long SuccessfulRuns,
    long FailedRuns,
    long RunsWithoutMeasurements,
    long RunsWithMeasurements,
    double? PassRatePercentage);
