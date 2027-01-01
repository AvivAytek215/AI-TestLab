using System.Collections.Immutable;

namespace AiTestLab.Api.Contracts;

/// <summary>An ordered history page and the number of matches before pagination.</summary>
public sealed record TestRunHistoryResponse(
    ImmutableArray<TestRunHistoryItemResponse> Items, int PageNumber, int PageSize, long TotalCount);

/// <summary>A run's identity, original start time and current evaluation without individual readings.</summary>
public sealed record TestRunHistoryItemResponse(
    Guid Id, string DeviceId, DateTimeOffset StartedAt, bool HasMeasurements, bool IsSuccessful);
