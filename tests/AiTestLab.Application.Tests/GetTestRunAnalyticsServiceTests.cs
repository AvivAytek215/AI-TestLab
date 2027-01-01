using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies analytics request normalization and delegation to storage.</summary>
public sealed class GetTestRunAnalyticsServiceTests
{
    private readonly Reader _reader = new();

    /// <summary>Omitted filters select all runs and a missing rate remains null.</summary>
    [Fact]
    public async Task DefaultQuery_ForwardsUnrestrictedFilters()
    {
        var result = await new GetTestRunAnalyticsService(_reader).ExecuteAsync(new());
        Assert.Equal(new TestRunAnalyticsQuery(null, null, null), _reader.Query);
        Assert.Same(_reader.Result, result);
        Assert.Null(result.PassRatePercentage);
    }

    /// <summary>Only surrounding whitespace is removed. Counts and the unrounded rate belong to the reader.</summary>
    [Fact]
    public async Task DeviceFilter_PreservesCaseAndForwardsEntireResult()
    {
        var query = new TestRunAnalyticsQuery("  Dev-A  b\t");
        _reader.Result = new(3_000_000_007, 1_000_000_000, 2_000_000_000, 7, 3_000_000_000, 1d / 3 * 100);
        using var source = new CancellationTokenSource();
        var result = await new GetTestRunAnalyticsService(_reader).ExecuteAsync(query, source.Token);

        Assert.Equal(new TestRunAnalyticsQuery("Dev-A  b"), _reader.Query);
        Assert.Equal("  Dev-A  b\t", query.DeviceId);
        Assert.Equal(source.Token, _reader.Token);
        Assert.Same(_reader.Result, result);
    }

    /// <summary>Equal instants remain inclusive even when the local clock readings appear reversed.</summary>
    [Fact]
    public async Task EqualBounds_NormalizeToTheSameUtcTick()
    {
        var instant = DateTimeOffset.UnixEpoch.AddTicks(7);
        var query = new TestRunAnalyticsQuery(StartedAtFrom: instant.ToOffset(TimeSpan.FromHours(4)),
            StartedAtTo: instant.ToOffset(TimeSpan.FromHours(-3)));
        await new GetTestRunAnalyticsService(_reader).ExecuteAsync(query);
        var sent = Assert.IsType<TestRunAnalyticsQuery>(_reader.Query);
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
        var query = lower ? new TestRunAnalyticsQuery(StartedAtFrom: time) : new(StartedAtTo: time);
        await new GetTestRunAnalyticsService(_reader).ExecuteAsync(query);
        var sent = Assert.IsType<TestRunAnalyticsQuery>(_reader.Query);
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
        var service = new GetTestRunAnalyticsService(_reader);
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
        var service = new GetTestRunAnalyticsService(_reader);
        await Assert.ThrowsAsync<ArgumentException>("DeviceId", () => service.ExecuteAsync(new(deviceId)));
        Assert.Null(_reader.Query);
    }

    /// <summary>Both the reader and query are required.</summary>
    [Fact]
    public async Task NullArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>("reader", () => new GetTestRunAnalyticsService(null!));
        var service = new GetTestRunAnalyticsService(_reader);
        await Assert.ThrowsAsync<ArgumentNullException>("query", () => service.ExecuteAsync(null!));
        Assert.Null(_reader.Query);
    }

    /// <summary>Pre-cancellation preserves the caller's token and prevents a read.</summary>
    [Fact]
    public async Task PreCanceledQuery_SkipsStorage()
    {
        var token = new CancellationToken(true);
        var service = new GetTestRunAnalyticsService(_reader);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(new(), token));
        Assert.Equal(token, error.CancellationToken);
        Assert.Null(_reader.Query);
    }

    private sealed class Reader : ITestRunAnalyticsReader
    {
        internal TestRunAnalyticsQuery? Query { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal TestRunAnalyticsResult Result { get; set; } = new(2, 0, 0, 2, 0, null);

        public Task<TestRunAnalyticsResult> ReadAsync(TestRunAnalyticsQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            Token = cancellationToken;
            return Task.FromResult(Result);
        }
    }
}
