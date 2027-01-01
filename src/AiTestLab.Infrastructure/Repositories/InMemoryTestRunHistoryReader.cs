using System.Collections.Immutable;
using AiTestLab.Application.Abstractions;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Reads immutable history pages from a specific in-memory repository.</summary>
/// <remarks>
/// Each status is captured under its run's gate, independently of other runs.
/// Direct changes through live references bypass the gate. A page is not a single point-in-time snapshot.
/// </remarks>
public sealed class InMemoryTestRunHistoryReader : ITestRunHistoryReader
{
    private readonly InMemoryTestRunRepository _repository;

    /// <summary>Uses the same repository instance that receives run additions and mutations.</summary>
    /// <exception cref="ArgumentNullException">The repository is null.</exception>
    public InMemoryTestRunHistoryReader(InMemoryTestRunRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException">The read was canceled, including while waiting for a run.</exception>
    public async Task<TestRunHistoryPage> ReadAsync(TestRunHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        // Only immutable fields participate in filtering and ordering. Off-page runs need no gate.
        var matches = new List<(Guid Id, DateTimeOffset StartedAt)>();
        foreach (var run in _repository.EnumerateRunMetadata())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (query.DeviceId is not null && !string.Equals(run.DeviceId, query.DeviceId, StringComparison.Ordinal))
                continue;
            if (run.StartedAt < query.StartedAtFrom || run.StartedAt > query.StartedAtTo)
                continue;

            matches.Add((run.Id, run.StartedAt));
        }

        cancellationToken.ThrowIfCancellationRequested();
        long total = matches.Count;
        var skip = checked(((long)query.PageNumber - 1) * query.PageSize);
        if (skip >= total)
            return new([], query.PageNumber, query.PageSize, total);

        matches.Sort(static (left, right) =>
        {
            var time = right.StartedAt.CompareTo(left.StartedAt);
            return time != 0 ? time : left.Id.CompareTo(right.Id);
        });

        var length = (int)Math.Min(query.PageSize, total - skip);
        var items = ImmutableArray.CreateBuilder<TestRunHistoryItem>(length);
        for (var i = 0; i < length; i++)
        {
            var item = await _repository.MutateAsync(matches[(int)skip + i].Id,
                static run => new TestRunHistoryItem(run.Id, run.DeviceId, run.StartedAt,
                    run.HasMeasurements, run.IsSuccessful), cancellationToken).ConfigureAwait(false);
            items.Add(item ?? throw new InvalidOperationException("A stored run disappeared during the history read."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(items.MoveToImmutable(), query.PageNumber, query.PageSize, total);
    }
}
