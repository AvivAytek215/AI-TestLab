using AiTestLab.Application.Abstractions;

namespace AiTestLab.Application.UseCases;

/// <summary>Validates trend filters and requests UTC buckets from storage.</summary>
public sealed class GetTestRunTrendsService
{
    private readonly ITestRunTrendsReader _reader;

    /// <summary>Initializes the service with the reader responsible for aggregation.</summary>
    /// <exception cref="ArgumentNullException">The reader is null.</exception>
    public GetTestRunTrendsService(ITestRunTrendsReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    /// <summary>Trims the optional device ID and converts both inclusive bounds to UTC.</summary>
    /// <returns>The reader's result for all matching runs.</returns>
    /// <exception cref="ArgumentNullException">The query is null.</exception>
    /// <exception cref="ArgumentException">The device ID is blank or the lower instant follows the upper instant.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The granularity is undefined.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the request.</exception>
    public Task<TestRunTrendsResult> ExecuteAsync(
        TestRunTrendsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(query.Granularity))
            throw new ArgumentOutOfRangeException(nameof(query.Granularity), query.Granularity, "Unknown trend granularity.");
        if (query.DeviceId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(query.DeviceId, nameof(query.DeviceId));
        if (query.StartedAtFrom > query.StartedAtTo)
            throw new ArgumentException("The lower bound cannot follow the upper bound.", nameof(query.StartedAtFrom));

        return _reader.ReadAsync(query with
        {
            DeviceId = query.DeviceId?.Trim(),
            StartedAtFrom = query.StartedAtFrom?.ToUniversalTime(),
            StartedAtTo = query.StartedAtTo?.ToUniversalTime()
        }, cancellationToken);
    }
}
