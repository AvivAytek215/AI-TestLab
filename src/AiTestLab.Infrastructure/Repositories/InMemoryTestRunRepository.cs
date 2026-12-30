using System.Collections.Concurrent;
using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Provides temporary, process-local storage for test runs.</summary>
/// <remarks>
/// Each repository instance stores references to mutable runs. Adds and lookups are thread-safe,
/// but callers must coordinate concurrent changes to a shared <see cref="TestRun"/>.
/// </remarks>
public sealed class InMemoryTestRunRepository : ITestRunRepository
{
    private readonly ConcurrentDictionary<Guid, TestRun> _runs = new();

    /// <summary>Stores the supplied run without replacing an existing entry.</summary>
    /// <param name="testRun">The run to store by reference.</param>
    /// <param name="cancellationToken">Checked before insertion.</param>
    /// <returns>A completed task after successful insertion.</returns>
    /// <exception cref="OperationCanceledException">Cancellation was requested before insertion.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="testRun"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The run ID is already present.</exception>
    public Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(testRun);

        if (!_runs.TryAdd(testRun.Id, testRun))
            throw new InvalidOperationException($"A test run with ID '{testRun.Id}' already exists.");

        return Task.CompletedTask;
    }

    /// <summary>Retrieves the original run instance by its identifier.</summary>
    /// <param name="id">The run identifier to look up.</param>
    /// <param name="cancellationToken">Checked before lookup.</param>
    /// <returns>A completed task containing the stored instance or <see langword="null"/> if absent.</returns>
    /// <exception cref="OperationCanceledException">Cancellation was requested before lookup.</exception>
    public Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _runs.TryGetValue(id, out var run);
        return Task.FromResult<TestRun?>(run);
    }
}
