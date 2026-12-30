namespace AiTestLab.Api.Contracts;

/// <summary>Summarizes a single run snapshot and its deviations in measurement insertion order.</summary>
public sealed record TestRunAnalysisResponse(
    Guid TestRunId,
    int TotalMeasurements,
    int PassedMeasurements,
    int FailedMeasurements,
    double PassRatePercentage,
    bool HasMeasurements,
    bool IsSuccessful,
    IReadOnlyList<MeasurementDeviationResponse> Deviations);

/// <summary>Describes a reading relative to its limits. Undefined or unrepresentable metrics are null.</summary>
public sealed record MeasurementDeviationResponse(
    Guid MeasurementId,
    string Type,
    string Unit,
    bool IsWithinRange,
    string Direction,
    double? AbsoluteDeviation,
    double? DeviationPercentage);
