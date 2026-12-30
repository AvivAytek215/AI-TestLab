namespace AiTestLab.Application.UseCases;

/// <summary>Summarizes the measurements and evaluation captured in a test run snapshot.</summary>
public sealed class TestRunAnalysisService
{
    /// <summary>Counts passing and failing measurements without changing the snapshot.</summary>
    /// <param name="snapshot">The existing test run snapshot to analyze.</param>
    /// <returns>The measurement counts, unrounded pass percentage and captured run status.</returns>
    /// <exception cref="ArgumentNullException">The snapshot is null.</exception>
    public TestRunAnalysisResult Execute(TestRunSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var total = snapshot.Measurements.Count;
        var passed = snapshot.Measurements.Count(measurement => measurement.IsWithinRange);
        var passRate = total == 0 ? 0d : (double)passed / total * 100;

        return new TestRunAnalysisResult(
            snapshot.Id, total, passed, total - passed, passRate,
            snapshot.HasMeasurements, snapshot.IsSuccessful);
    }
}

/// <summary>Describes the measurement results and domain status of a single test run.</summary>
/// <param name="TestRunId">The identifier of the analyzed run.</param>
/// <param name="TotalMeasurements">The number of recorded readings.</param>
/// <param name="PassedMeasurements">The number of readings within their limits.</param>
/// <param name="FailedMeasurements">The number of readings outside their limits.</param>
/// <param name="PassRatePercentage">The percentage of readings that passed, or zero for an empty run.</param>
/// <param name="HasMeasurements">Whether the snapshot reports any measurements.</param>
/// <param name="IsSuccessful">The overall evaluation captured in the snapshot.</param>
public sealed record TestRunAnalysisResult(
    Guid TestRunId,
    int TotalMeasurements,
    int PassedMeasurements,
    int FailedMeasurements,
    double PassRatePercentage,
    bool HasMeasurements,
    bool IsSuccessful);
