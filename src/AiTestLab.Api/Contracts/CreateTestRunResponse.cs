namespace AiTestLab.Api.Contracts;

/// <summary>Describes a successfully stored test run.</summary>
/// <param name="Id">The generated run identifier.</param>
/// <param name="DeviceId">The normalized device identifier.</param>
/// <param name="StartedAt">The recorded start time with its original offset.</param>
public sealed record CreateTestRunResponse(Guid Id, string DeviceId, DateTimeOffset StartedAt);
