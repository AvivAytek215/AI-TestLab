using AiTestLab.Domain.Entities;

namespace AiTestLab.Application.Abstractions;

/// <summary>Defines asynchronous operations for adding, retrieving, and updating test runs.</summary>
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

    /// <summary>Serializes a synchronous change or snapshot read with other callbacks for the same run.</summary>
    /// <param name="id">The identifier of the existing run.</param>
    /// <param name="mutation">A short callback that returns a non-null result and completes all work before returning.</param>
    /// <param name="cancellationToken">Checked before lookup, while waiting, and before invoking the callback.</param>
    /// <typeparam name="TResult">The reference type returned by the callback.</typeparam>
    /// <returns>The callback result, or <see langword="null"/> for a missing run, in which case the callback is skipped.</returns>
    /// <remarks>
    /// Snapshot readers must copy live collections before returning.
    /// Only cooperating callers are protected. Do not nest mutations or start asynchronous work in the callback.
    /// Cancellation does not interrupt a running callback. Exceptions propagate and access is always released.
    /// Changes made before an exception may remain visible.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The callback is null.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was observed before the callback began.</exception>
    Task<TResult?> MutateAsync<TResult>(
        Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
        where TResult : class;
}
