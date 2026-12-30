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

    /// <summary>Looks up a run without changing it.</summary>
    /// <param name="id">The run identifier.</param>
    /// <param name="cancellationToken">A token forwarded to the repository.</param>
    /// <returns>A task yielding the matching run or <see langword="null"/> if absent.</returns>
    /// <exception cref="OperationCanceledException">The lookup was canceled.</exception>
    public Task<TestRun?> ExecuteAsync(Guid id, CancellationToken cancellationToken = default) =>
        _repository.GetByIdAsync(id, cancellationToken);
}
