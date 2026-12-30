namespace AiTestLab.Api.Contracts;

/// <summary>Describes the stored reading and its evaluation against the supplied limits.</summary>
public sealed record AddMeasurementResponse(
    Guid Id, string Type, double Value, string Unit, MeasurementRangeResponse AllowedRange, bool IsWithinRange);

/// <summary>Describes the inclusive lower and upper limits of a reading.</summary>
public sealed record MeasurementRangeResponse(double Min, double Max);
