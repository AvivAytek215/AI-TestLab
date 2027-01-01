using System.Collections.Concurrent;
using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Provides temporary, process-local storage for test runs.</summary>
/// <remarks>
/// Only mutations submitted through this instance are serialized per run.
/// Direct access through the original or retrieved reference bypasses synchronization.
/// </remarks>
public sealed class InMemoryTestRunRepository : ITestRunRepository
{
    private readonly ConcurrentDictionary<Guid, Entry> _runs = new();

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

        if (!_runs.TryAdd(testRun.Id, new Entry(testRun)))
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
        _runs.TryGetValue(id, out var entry);
        return Task.FromResult(entry?.Run);
    }

    /// <inheritdoc />
    public async Task<TResult?> MutateAsync<TResult>(
        Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
        where TResult : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(mutation);

        if (!_runs.TryGetValue(id, out var entry))
            return null;

        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return mutation(entry.Run);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    /// <summary>Enumerates immutable run metadata without exposing entries or reading measurements.</summary>
    /// <remarks>Concurrent additions may appear during enumeration. Existing entries are never removed.</remarks>
    internal IEnumerable<(Guid Id, string DeviceId, DateTimeOffset StartedAt)> EnumerateRunMetadata()
    {
        foreach (var pair in _runs)
        {
            var run = pair.Value.Run;
            yield return (run.Id, run.DeviceId, run.StartedAt);
        }
    }

    private sealed class Entry(TestRun run)
    {
        internal TestRun Run { get; } = run;
        internal SemaphoreSlim Gate { get; } = new(1, 1);
    }
}
