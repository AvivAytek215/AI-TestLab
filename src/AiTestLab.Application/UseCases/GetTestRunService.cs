using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;

namespace AiTestLab.Application.UseCases;

/// <summary>Retrieves a test run by its identifier.</summary>
public sealed class GetTestRunService
{
    private readonly ITestRunRepository _repository;

    /// <summary>Initializes the lookup service.</summary>
    /// <param name="repository">The repository to query.</param>
    /// <exception cref="ArgumentNullException"><paramref name="repository"/> is null.</exception>
    public GetTestRunService(ITestRunRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <summary>Captures the run status and ordered measurements under the same exclusive access as writers.</summary>
    /// <param name="id">The run identifier.</param>
    /// <param name="cancellationToken">A token observed before and while waiting for access.</param>
    /// <returns>A snapshot of the matching run or <see langword="null"/> if absent.</returns>
    /// <exception cref="OperationCanceledException">The lookup was canceled.</exception>
    public Task<TestRunSnapshot?> ExecuteAsync(Guid id, CancellationToken cancellationToken = default) =>
        _repository.MutateAsync(id, static run => new TestRunSnapshot(
            run.Id, run.DeviceId, run.StartedAt, run.HasMeasurements, run.IsSuccessful,
            run.Measurements.ToList().AsReadOnly()), cancellationToken);
}

/// <summary>Captures the domain evaluation and a detached list of immutable readings at one point in time.</summary>
public sealed record TestRunSnapshot(
    Guid Id,
    string DeviceId,
    DateTimeOffset StartedAt,
    bool HasMeasurements,
    bool IsSuccessful,
    IReadOnlyList<Measurement> Measurements);
