using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies request validation and the boundary between Application and history storage.</summary>
public sealed class GetTestRunHistoryServiceTests
{
    private readonly Reader _reader = new();

    /// <summary>A default request has no filters and can return an empty first page.</summary>
    [Fact]
    public async Task Defaults_RequestFirstPageWithoutFilters()
    {
        var page = await new GetTestRunHistoryService(_reader).ExecuteAsync(new());
        Assert.Equal(new TestRunHistoryQuery(null, null, null, 1, 25), _reader.Query);
        Assert.Empty(page.Items);
        Assert.Equal((1, 25, 0L), (page.PageNumber, page.PageSize, page.TotalCount));
    }

    /// <summary>Pagination is validated before any storage operation.</summary>
    [Theory]
    [InlineData(0, 25)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    [InlineData(1, 101)]
    public async Task InvalidPagination_SkipsReader(int number, int size)
    {
        var service = new GetTestRunHistoryService(_reader);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.ExecuteAsync(new(PageNumber: number, PageSize: size)));
        Assert.Null(_reader.Query);
    }

    /// <summary>A supplied blank ID must never broaden the query to all devices.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("  \t")]
    public async Task BlankDeviceId_SkipsReader(string deviceId)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new GetTestRunHistoryService(_reader).ExecuteAsync(new(deviceId)));
        Assert.Null(_reader.Query);
    }

    /// <summary>Equal instants are valid inclusive bounds even when local clock times are reversed.</summary>
    [Fact]
    public async Task Filters_NormalizeWithoutChangingInputOrLosingTicks()
    {
        var instant = DateTimeOffset.UnixEpoch.AddTicks(7);
        var query = new TestRunHistoryQuery("  Dev-A  ", instant.ToOffset(TimeSpan.FromHours(3)),
            instant.ToOffset(TimeSpan.FromHours(-5)), 2, 100);
        using var source = new CancellationTokenSource();
        await new GetTestRunHistoryService(_reader).ExecuteAsync(query, source.Token);
        var sent = Assert.IsType<TestRunHistoryQuery>(_reader.Query);
        Assert.Equal("Dev-A", sent.DeviceId);
        Assert.True(instant.EqualsExact(sent.StartedAtFrom!.Value));
        Assert.True(instant.EqualsExact(sent.StartedAtTo!.Value));
        Assert.Equal((2, 100), (sent.PageNumber, sent.PageSize));
        Assert.Equal(source.Token, _reader.Token);
        Assert.Equal("  Dev-A  ", query.DeviceId);
    }

    /// <summary>Either time bound can be supplied independently.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleBound_LeavesOtherEndOpen(bool lower)
    {
        var instant = DateTimeOffset.UnixEpoch;
        var query = lower ? new TestRunHistoryQuery(StartedAtFrom: instant) : new(StartedAtTo: instant);
        await new GetTestRunHistoryService(_reader).ExecuteAsync(query);
        Assert.Equal(query, _reader.Query);
    }

    /// <summary>One tick of inversion is invalid even if local clock order looks valid.</summary>
    [Fact]
    public async Task ReversedInstants_SkipReader()
    {
        var end = DateTimeOffset.UnixEpoch;
        var start = end.AddTicks(1).ToOffset(TimeSpan.FromHours(-1));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new GetTestRunHistoryService(_reader).ExecuteAsync(new(StartedAtFrom: start, StartedAtTo: end)));
        Assert.Null(_reader.Query);
    }

    /// <summary>Application preserves storage order, offsets, current status and the unpaged count.</summary>
    [Fact]
    public async Task LaterPage_PreservesNewestFirstAndAscendingIdsForTies()
    {
        var time = DateTimeOffset.UnixEpoch;
        var first = new TestRunHistoryItem(new Guid(1, 0, 0, new byte[8]), "A",
            time.ToOffset(TimeSpan.FromHours(-4)), false, false);
        var second = new TestRunHistoryItem(new Guid(2, 0, 0, new byte[8]), "B", time, true, true);
        var older = new TestRunHistoryItem(Guid.NewGuid(), "C", time.AddTicks(-1), true, false);
        _reader.Page = new([first, second, older], 2, 3, 8);
        var page = await new GetTestRunHistoryService(_reader).ExecuteAsync(new(PageNumber: 2, PageSize: 3));
        Assert.Same(_reader.Page, page);
        Assert.Equal(new[] { first, second, older }, page.Items);
        Assert.True(first.StartedAt.EqualsExact(page.Items[0].StartedAt));
    }

    /// <summary>Missing dependencies, null requests and prior cancellation fail before reading.</summary>
    [Fact]
    public async Task Guards_SkipReader()
    {
        Assert.Throws<ArgumentNullException>(() => new GetTestRunHistoryService(null!));
        var service = new GetTestRunHistoryService(_reader);
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.ExecuteAsync(null!));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(new(), new(true)));
        Assert.Null(_reader.Query);
    }

    private sealed class Reader : ITestRunHistoryReader
    {
        internal TestRunHistoryQuery? Query { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal TestRunHistoryPage Page { get; set; } = new([], 1, 25, 0);

        public Task<TestRunHistoryPage> ReadAsync(TestRunHistoryQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            Token = cancellationToken;
            return Task.FromResult(Page);
        }
    }
}
