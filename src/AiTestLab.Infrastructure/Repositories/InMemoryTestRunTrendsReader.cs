using System.Collections.Immutable;
using AiTestLab.Application.Abstractions;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Groups matching runs from the shared repository into populated UTC calendar periods.</summary>
/// <remarks>Each status is synchronized with cooperating writers for one run. Concurrent additions
/// may be missed and direct writes through live references bypass synchronization.</remarks>
public sealed class InMemoryTestRunTrendsReader : ITestRunTrendsReader
{
    private readonly InMemoryTestRunRepository _repository;

    /// <summary>Uses the repository that owns the runs and their individual gates.</summary>
    /// <exception cref="ArgumentNullException">The repository is null.</exception>
    public InMemoryTestRunTrendsReader(InMemoryTestRunRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException">The scan, gate wait or aggregation was canceled.</exception>
    public async Task<TestRunTrendsResult> ReadAsync(
        TestRunTrendsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var periods = new SortedDictionary<DateTimeOffset, Counts>();
        foreach (var run in _repository.EnumerateRunMetadata())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (query.DeviceId is not null && !string.Equals(run.DeviceId, query.DeviceId, StringComparison.Ordinal))
                continue;
            if (run.StartedAt < query.StartedAtFrom || run.StartedAt > query.StartedAtTo)
                continue;

            var start = BucketStart(run.StartedAt, query.Granularity);
            var status = await _repository.MutateAsync(run.Id,
                static current => new Status(current.HasMeasurements, current.IsSuccessful),
                cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("A stored run disappeared during the trends read.");

            if (!periods.TryGetValue(start, out var counts))
                periods.Add(start, counts = new Counts());
            counts.Add(status);
        }

        var buckets = ImmutableArray.CreateBuilder<TestRunTrendBucket>(periods.Count);
        foreach (var (start, counts) in periods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buckets.Add(counts.ToBucket(start));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(query.Granularity, buckets.MoveToImmutable());
    }

    private static DateTimeOffset BucketStart(DateTimeOffset startedAt, TestRunTrendGranularity granularity)
    {
        var utc = startedAt.ToUniversalTime();
        var day = new DateTimeOffset(utc.Date, TimeSpan.Zero);
        return granularity switch
        {
            TestRunTrendGranularity.Day => day,
            // 0001-01-01 was Monday, so shifting back to Monday cannot underflow.
            TestRunTrendGranularity.Week => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
            TestRunTrendGranularity.Month => day.AddDays(1 - day.Day),
            _ => throw new ArgumentOutOfRangeException(nameof(granularity))
        };
    }

    private sealed record Status(bool HasMeasurements, bool IsSuccessful);

    private sealed class Counts
    {
        private long _successful, _failed, _empty;

        internal void Add(Status status)
        {
            checked
            {
                if (!status.HasMeasurements)
                    _empty++;
                else if (status.IsSuccessful)
                    _successful++;
                else
                    _failed++;
            }
        }

        internal TestRunTrendBucket ToBucket(DateTimeOffset start)
        {
            var measured = checked(_successful + _failed);
            double? rate = measured == 0 ? null : (double)_successful / measured * 100d;
            return new(start, checked(measured + _empty), _successful, _failed, _empty, measured, rate);
        }
    }
}
