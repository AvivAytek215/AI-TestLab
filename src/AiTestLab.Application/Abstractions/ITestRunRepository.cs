using AiTestLab.Domain.Entities;

namespace AiTestLab.Application.Abstractions;

/// <summary>Defines asynchronous operations for adding and retrieving test runs.</summary>
public interface ITestRunRepository
{
    /// <summary>Adds a test run to the repository.</summary>
    /// <param name="testRun">The test run to add.</param>
    /// <param name="cancellationToken">An optional token for requesting cancellation of the operation.</param>
    /// <returns>A task that completes when the repository has added the run.</returns>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default);

    /// <summary>Looks up a test run by its unique identifier.</summary>
    /// <param name="id">The identifier of the test run to retrieve.</param>
    /// <param name="cancellationToken">An optional token for requesting cancellation of the lookup.</param>
    /// <returns>A task whose result is the matching run, or <see langword="null"/> if no run has that identifier.</returns>
    /// <exception cref="OperationCanceledException">The lookup was canceled.</exception>
    Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
