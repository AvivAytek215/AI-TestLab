using AiTestLab.Application.Abstractions;

namespace AiTestLab.Application.UseCases;

/// <summary>Validates a history request and retrieves one page of test run summaries.</summary>
public sealed class GetTestRunHistoryService
{
    private readonly ITestRunHistoryReader _reader;

    /// <summary>Initializes the service with the reader responsible for filtering and pagination.</summary>
    /// <exception cref="ArgumentNullException">The reader is null.</exception>
    public GetTestRunHistoryService(ITestRunHistoryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    /// <summary>Trims the optional device ID and converts inclusive date bounds to UTC before reading.</summary>
    /// <exception cref="ArgumentNullException">The query is null.</exception>
    /// <exception cref="ArgumentException">The device ID is blank or the start interval is reversed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The page number is below one or the size is outside 1 to 100.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the request.</exception>
    public Task<TestRunHistoryPage> ExecuteAsync(TestRunHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageNumber, 1, nameof(query.PageNumber));
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1, nameof(query.PageSize));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, 100, nameof(query.PageSize));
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
