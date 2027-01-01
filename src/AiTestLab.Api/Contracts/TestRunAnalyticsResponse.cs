namespace AiTestLab.Api.Contracts;

/// <summary>Aggregate outcomes for all matching runs, with a null pass rate when none have readings.</summary>
public sealed record TestRunAnalyticsResponse(
    long TotalRuns,
    long SuccessfulRuns,
    long FailedRuns,
    long RunsWithoutMeasurements,
    long RunsWithMeasurements,
    double? PassRatePercentage);
