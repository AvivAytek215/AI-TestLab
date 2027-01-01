using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies trend request normalization and delegation to storage.</summary>
public sealed class GetTestRunTrendsServiceTests
{
    private readonly Reader _reader = new();

    /// <summary>Omitted filters select all runs and daily buckets are the default.</summary>
    [Fact]
    public async Task DefaultQuery_ForwardsUnrestrictedFilters()
    {
        var result = await new GetTestRunTrendsService(_reader).ExecuteAsync(new());
        Assert.Equal(new TestRunTrendsQuery(null, null, null, TestRunTrendGranularity.Day), _reader.Query);
        Assert.Same(_reader.Result, result);
        Assert.True(result.Buckets.IsEmpty);
    }

    /// <summary>Only surrounding whitespace is removed. Counts and the unrounded rate belong to the reader.</summary>
    [Fact]
    public async Task DeviceFilter_PreservesCaseAndForwardsEntireResult()
    {
        var query = new TestRunTrendsQuery("  Dev-A  b\t");
        _reader.Result = new(TestRunTrendGranularity.Day,
            [new(DateTimeOffset.UnixEpoch, 4, 1, 2, 1, 3, 1d / 3 * 100d)]);
        using var source = new CancellationTokenSource();
        var result = await new GetTestRunTrendsService(_reader).ExecuteAsync(query, source.Token);

        Assert.Equal(new TestRunTrendsQuery("Dev-A  b"), _reader.Query);
        Assert.Equal("  Dev-A  b\t", query.DeviceId);
        Assert.Equal(source.Token, _reader.Token);
        Assert.Same(_reader.Result, result);
    }

    /// <summary>Equal instants remain inclusive even when the local clock readings appear reversed.</summary>
    [Fact]
    public async Task EqualBounds_NormalizeToTheSameUtcTick()
    {
        var instant = DateTimeOffset.UnixEpoch.AddTicks(7);
        var query = new TestRunTrendsQuery(StartedAtFrom: instant.ToOffset(TimeSpan.FromHours(4)),
            StartedAtTo: instant.ToOffset(TimeSpan.FromHours(-3)));
        await new GetTestRunTrendsService(_reader).ExecuteAsync(query);
        var sent = Assert.IsType<TestRunTrendsQuery>(_reader.Query);
        Assert.True(instant.EqualsExact(sent.StartedAtFrom!.Value));
        Assert.True(instant.EqualsExact(sent.StartedAtTo!.Value));
    }

    /// <summary>One-sided intervals retain their open end and do not require a device filter.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleBound_LeavesOtherEndOpen(bool lower)
    {
        var time = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromMinutes(-210));
        var query = lower ? new TestRunTrendsQuery(StartedAtFrom: time) : new(StartedAtTo: time);
        await new GetTestRunTrendsService(_reader).ExecuteAsync(query);
        var sent = Assert.IsType<TestRunTrendsQuery>(_reader.Query);
        Assert.Null(sent.DeviceId);
        Assert.Null(lower ? sent.StartedAtTo : sent.StartedAtFrom);
        Assert.True(DateTimeOffset.UnixEpoch.EqualsExact((lower ? sent.StartedAtFrom : sent.StartedAtTo)!.Value));
    }

    /// <summary>A one-tick reversal is invalid even when local clock readings appear ordered.</summary>
    [Fact]
    public async Task ReversedInstants_SkipStorage()
    {
        var end = DateTimeOffset.UnixEpoch;
        var start = end.AddTicks(1).ToOffset(TimeSpan.FromHours(-1));
        var service = new GetTestRunTrendsService(_reader);
        await Assert.ThrowsAsync<ArgumentException>("StartedAtFrom", () =>
            service.ExecuteAsync(new(StartedAtFrom: start, StartedAtTo: end)));
        Assert.Null(_reader.Query);
    }

    /// <summary>A blank device must never silently broaden a query.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task BlankDevice_SkipsStorage(string deviceId)
    {
        var service = new GetTestRunTrendsService(_reader);
        await Assert.ThrowsAsync<ArgumentException>("DeviceId", () => service.ExecuteAsync(new(deviceId)));
        Assert.Null(_reader.Query);
    }

    /// <summary>Both the reader and query are required.</summary>
    [Fact]
    public async Task NullArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>("reader", () => new GetTestRunTrendsService(null!));
        var service = new GetTestRunTrendsService(_reader);
        await Assert.ThrowsAsync<ArgumentNullException>("query", () => service.ExecuteAsync(null!));
        Assert.Null(_reader.Query);
    }

    /// <summary>Pre-cancellation preserves the caller's token and prevents a read.</summary>
    [Fact]
    public async Task PreCanceledQuery_SkipsStorage()
    {
        var token = new CancellationToken(true);
        var service = new GetTestRunTrendsService(_reader);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(new(), token));
        Assert.Equal(token, error.CancellationToken);
        Assert.Null(_reader.Query);
    }

    /// <summary>The reader returns UTC starts even when the local date is Sunday in the previous month.</summary>
    [Theory]
    [InlineData(TestRunTrendGranularity.Day, 3)]
    [InlineData(TestRunTrendGranularity.Week, 15)]
    [InlineData(TestRunTrendGranularity.Month, 1)]
    public async Task SparseSeries_PreservesUtcBoundariesAndGaps(TestRunTrendGranularity granularity, int day)
    {
        var first = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var next = new DateTimeOffset(2024, 4, day, 0, 0, 0, TimeSpan.Zero);
        var query = new TestRunTrendsQuery(StartedAtFrom: first.ToOffset(TimeSpan.FromHours(-5)),
            Granularity: granularity);
        _reader.Result = new(granularity, [new(first, 1, 0, 0, 1, 0, null), new(next, 1, 1, 0, 0, 1, 100)]);

        var result = await new GetTestRunTrendsService(_reader).ExecuteAsync(query);

        Assert.Equal(granularity, _reader.Query!.Granularity);
        Assert.True(first.EqualsExact(_reader.Query.StartedAtFrom!.Value));
        Assert.Same(_reader.Result, result);
        Assert.Collection(result.Buckets,
            bucket => Assert.True(first.EqualsExact(bucket.BucketStartUtc)),
            bucket => Assert.True(next.EqualsExact(bucket.BucketStartUtc)));
    }

    /// <summary>Unknown calendar periods never reach storage.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(99)]
    public async Task UndefinedGranularity_SkipsStorage(int value)
    {
        var service = new GetTestRunTrendsService(_reader);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("Granularity", () =>
            service.ExecuteAsync(new(Granularity: (TestRunTrendGranularity)value)));
        Assert.Null(_reader.Query);
    }

    private sealed class Reader : ITestRunTrendsReader
    {
        internal TestRunTrendsQuery? Query { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal TestRunTrendsResult Result { get; set; } = new(TestRunTrendGranularity.Day, []);

        public Task<TestRunTrendsResult> ReadAsync(TestRunTrendsQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            Token = cancellationToken;
            return Task.FromResult(Result);
        }
    }
}
