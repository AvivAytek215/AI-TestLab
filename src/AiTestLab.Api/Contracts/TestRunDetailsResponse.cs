namespace AiTestLab.Api.Contracts;

/// <summary>Describes a test run, its aggregate evaluation and its measurements in insertion order.</summary>
public sealed record TestRunDetailsResponse(
    Guid Id,
    string DeviceId,
    DateTimeOffset StartedAt,
    bool HasMeasurements,
    bool IsSuccessful,
    IReadOnlyList<AddMeasurementResponse> Measurements);
