using AiTestLab.Application.Abstractions;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Aggregates all matching runs in the supplied in-memory repository.</summary>
/// <remarks>
/// Each classification is synchronized with cooperating writers for that run only.
/// Concurrent additions may be included or missed. Direct writes through live references bypass the gate.
/// </remarks>
public sealed class InMemoryTestRunAnalyticsReader : ITestRunAnalyticsReader
{
    private readonly InMemoryTestRunRepository _repository;

    /// <summary>Uses the repository instance that owns the runs and their synchronization gates.</summary>
    /// <exception cref="ArgumentNullException">The repository is null.</exception>
    public InMemoryTestRunAnalyticsReader(InMemoryTestRunRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException">Cancellation was observed during the scan or a gate wait.</exception>
    public async Task<TestRunAnalyticsResult> ReadAsync(
        TestRunAnalyticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        long successfulRuns = 0, failedRuns = 0, runsWithoutMeasurements = 0;

        foreach (var run in _repository.EnumerateRunMetadata())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (query.DeviceId is not null && !string.Equals(run.DeviceId, query.DeviceId, StringComparison.Ordinal))
                continue;
            if (run.StartedAt < query.StartedAtFrom || run.StartedAt > query.StartedAtTo)
                continue;

            var status = await _repository.MutateAsync(run.Id,
                static current => new Status(current.HasMeasurements, current.IsSuccessful),
                cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("A stored run disappeared during the analytics read.");

            checked
            {
                if (!status.HasMeasurements)
                    runsWithoutMeasurements++;
                else if (status.IsSuccessful)
                    successfulRuns++;
                else
                    failedRuns++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var runsWithMeasurements = checked(successfulRuns + failedRuns);
        var totalRuns = checked(runsWithMeasurements + runsWithoutMeasurements);
        double? passRate = runsWithMeasurements == 0 ? null : (double)successfulRuns / runsWithMeasurements * 100d;
        return new(totalRuns, successfulRuns, failedRuns, runsWithoutMeasurements, runsWithMeasurements, passRate);
    }

    private sealed record Status(bool HasMeasurements, bool IsSuccessful);
}
