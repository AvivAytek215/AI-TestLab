using AiTestLab.Application.Abstractions;

namespace AiTestLab.Application.UseCases;

/// <summary>Validates analytics filters and requests a single aggregate from storage.</summary>
public sealed class GetTestRunAnalyticsService
{
    private readonly ITestRunAnalyticsReader _reader;

    /// <summary>Initializes the service with the reader responsible for aggregation.</summary>
    /// <exception cref="ArgumentNullException">The reader is null.</exception>
    public GetTestRunAnalyticsService(ITestRunAnalyticsReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    /// <summary>Trims the optional device ID and converts both inclusive bounds to UTC.</summary>
    /// <returns>The reader's result for all matching runs.</returns>
    /// <exception cref="ArgumentNullException">The query is null.</exception>
    /// <exception cref="ArgumentException">The device ID is blank or the lower instant follows the upper instant.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the request.</exception>
    public Task<TestRunAnalyticsResult> ExecuteAsync(
        TestRunAnalyticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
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
