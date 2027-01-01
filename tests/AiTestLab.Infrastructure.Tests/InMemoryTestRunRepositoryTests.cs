using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using AiTestLab.Infrastructure.Repositories;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Verifies repository identity, cancellation, and concurrent access.</summary>
public class InMemoryTestRunRepositoryTests
{
    private readonly InMemoryTestRunRepository _repository = new();
    private readonly TestRun _run = new("Device A", DateTimeOffset.UnixEpoch);

    /// <summary>Lookups return the original object, including changes made after insertion.</summary>
    [Fact]
    public async Task GetByIdAsync_ReturnsStoredReference()
    {
        await _repository.AddAsync(_run);
        _run.AddMeasurement(new Measurement("Voltage", 5, "V", new MeasurementRange(4, 6)));

        var result = await _repository.GetByIdAsync(_run.Id);

        Assert.Same(_run, result);
        Assert.Single(result!.Measurements);
    }

    /// <summary>An unrelated ID does not match an existing entry.</summary>
    [Fact]
    public async Task GetByIdAsync_ReturnsNullForMissingId()
    {
        await _repository.AddAsync(_run);
        Assert.Null(await _repository.GetByIdAsync(Guid.Empty));
    }

    /// <summary>Repository instances do not share storage.</summary>
    [Fact]
    public async Task SeparateInstances_HaveIndependentStorage()
    {
        await _repository.AddAsync(_run);
        var other = new InMemoryTestRunRepository();
        Assert.Null(await other.GetByIdAsync(_run.Id));
    }

    /// <summary>A rejected duplicate leaves the stored run intact.</summary>
    [Fact]
    public async Task AddAsync_RejectsDuplicateId()
    {
        await _repository.AddAsync(_run);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AddAsync(_run));
        Assert.Same(_run, await _repository.GetByIdAsync(_run.Id));
    }

    /// <summary>Null input identifies the invalid argument.</summary>
    [Fact]
    public async Task AddAsync_RejectsNull()
    {
        var error = await Assert.ThrowsAsync<ArgumentNullException>(() => _repository.AddAsync(null!));
        Assert.Equal("testRun", error.ParamName);
    }

    /// <summary>A canceled insertion leaves no entry behind.</summary>
    [Fact]
    public async Task AddAsync_CancellationPreventsInsertion()
    {
        var token = new CancellationToken(canceled: true);
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => _repository.AddAsync(_run, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Null(await _repository.GetByIdAsync(_run.Id));
    }

    /// <summary>A canceled lookup fails even when the requested run exists.</summary>
    [Fact]
    public async Task GetByIdAsync_HonorsCancellation()
    {
        await _repository.AddAsync(_run);
        var token = new CancellationToken(canceled: true);
        var error = await Assert.ThrowsAsync<OperationCanceledException>(
            () => _repository.GetByIdAsync(_run.Id, token));

        Assert.Equal(token, error.CancellationToken);
    }

    /// <summary>Concurrent writers can read existing entries and their own successful inserts.</summary>
    [Fact]
    public async Task ConcurrentAddsAndLookups_PreserveAllRuns()
    {
        await _repository.AddAsync(_run);
        var runs = Enumerable.Range(1, 64)
            .Select(i => new TestRun($"Device {i}", DateTimeOffset.UnixEpoch)).ToArray();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = runs.Select(async run =>
        {
            await start.Task;
            await _repository.AddAsync(run);
            Assert.Same(_run, await _repository.GetByIdAsync(_run.Id));
            Assert.Same(run, await _repository.GetByIdAsync(run.Id));
        }).ToArray();

        start.SetResult();
        await Task.WhenAll(workers);

        foreach (var run in runs)
            Assert.Same(run, await _repository.GetByIdAsync(run.Id));
    }

    /// <summary>Exactly one writer succeeds when several attempt to store the same ID.</summary>
    [Fact]
    public async Task ConcurrentDuplicateAdds_AllowExactlyOneInsert()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(0, 32).Select(async _ =>
        {
            await start.Task;
            return await Record.ExceptionAsync(() => _repository.AddAsync(_run));
        }).ToArray();

        start.SetResult();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, error => error is null);
        Assert.All(results.Where(error => error is not null),
            error => Assert.IsType<InvalidOperationException>(error));
        Assert.Same(_run, await _repository.GetByIdAsync(_run.Id));
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>A service write waits for the current callback and persists its result.</summary>
    [Fact]
    public async Task MutateAsync_SerializesSameRunWrites()
    {
        var service = new AddMeasurementService(_repository);
        Task<Measurement?>? pending = null;
        await WhileRunIsBusyAsync(() =>
        {
            pending = service.ExecuteAsync(_run.Id, "Voltage", 7, "V", 4, 6);
            Assert.False(pending.IsCompleted);
            Assert.Empty(_run.Measurements);
            return Task.CompletedTask;
        });

        var result = await pending!.WaitAsync(Timeout);
        Assert.NotNull(result);
        Assert.False(result.IsWithinRange);
        var stored = await _repository.GetByIdAsync(_run.Id);
        Assert.Same(result, Assert.Single(stored!.Measurements));
    }

    /// <summary>Another run remains writable while the first callback is active.</summary>
    [Fact]
    public async Task MutateAsync_AllowsIndependentRuns()
    {
        var other = new TestRun("Device B", DateTimeOffset.UnixEpoch);
        await _repository.AddAsync(other);
        await WhileRunIsBusyAsync(async () =>
        {
            var result = await _repository.MutateAsync(other.Id, run => run.DeviceId).WaitAsync(Timeout);
            Assert.Equal(other.DeviceId, result);
        });
    }

    /// <summary>A canceled waiter skips its callback and leaves access available to later writers.</summary>
    [Fact]
    public async Task MutateAsync_CancelsWaitingWriter()
    {
        using var source = new CancellationTokenSource();
        var invoked = false;
        await WhileRunIsBusyAsync(async () =>
        {
            var pending = _repository.MutateAsync(_run.Id, run =>
            {
                invoked = true;
                return run.DeviceId;
            }, source.Token);
            Assert.False(pending.IsCompleted);
            source.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
        });

        Assert.Equal(_run.DeviceId, await _repository.MutateAsync(_run.Id, run => run.DeviceId).WaitAsync(Timeout));
        Assert.False(invoked);
    }

    /// <summary>Duplicate rejection propagates without blocking the next valid append.</summary>
    [Fact]
    public async Task MutateAsync_ReleasesAccessAfterDomainFailure()
    {
        await _repository.AddAsync(_run);
        var service = new AddMeasurementService(_repository);
        var first = await service.ExecuteAsync(_run.Id, "Voltage", 5, "V", 4, 6);
        Assert.NotNull(first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.MutateAsync(_run.Id, run =>
        {
            run.AddMeasurement(first);
            return first;
        }));

        var second = await service.ExecuteAsync(_run.Id, "Voltage", 6, "V", 4, 6).WaitAsync(Timeout);
        Assert.Collection(_run.Measurements, item => Assert.Same(first, item), item => Assert.Same(second, item));
    }

    /// <summary>Missing runs never invoke the callback or create a run.</summary>
    [Fact]
    public async Task MutateAsync_SkipsMissingRun()
    {
        Assert.Null(await _repository.MutateAsync<string>(_run.Id, _ => throw new InvalidOperationException()));
        Assert.Null(await _repository.GetByIdAsync(_run.Id));
    }

    /// <summary>A read waits for the active writer and retains its result after a later append.</summary>
    [Fact]
    public async Task GetTestRun_WaitsForWriterAndDetachesMeasurements()
    {
        var service = new GetTestRunService(_repository);
        var first = new Measurement("Voltage", 5, "V", new MeasurementRange(4, 6));
        Task<TestRunSnapshot?>? pending = null;
        await WhileRunIsBusyAsync(() =>
        {
            pending = service.ExecuteAsync(_run.Id);
            Assert.False(pending.IsCompleted);
            return Task.CompletedTask;
        }, run => run.AddMeasurement(first));

        var snapshot = await pending!.WaitAsync(Timeout);
        Assert.NotNull(snapshot);
        await new AddMeasurementService(_repository).ExecuteAsync(_run.Id, "Voltage", 7, "V", 4, 6);
        Assert.True(snapshot.HasMeasurements);
        Assert.True(snapshot.IsSuccessful);
        Assert.Same(first, Assert.Single(snapshot.Measurements));
        var latest = await service.ExecuteAsync(_run.Id);
        Assert.NotNull(latest);
        Assert.False(latest.IsSuccessful);
        Assert.Equal(2, latest.Measurements.Count);
    }

    /// <summary>Readers see additions to their own repository only, including additions after construction.</summary>
    [Fact]
    public async Task History_SharesOnlyTheSuppliedStore()
    {
        Assert.Throws<ArgumentNullException>(() => new InMemoryTestRunHistoryReader(null!));
        var reader = new InMemoryTestRunHistoryReader(_repository);
        var empty = await reader.ReadAsync(new());
        Assert.True(empty.Items.IsEmpty);
        Assert.Equal((1, 25, 0L), (empty.PageNumber, empty.PageSize, empty.TotalCount));

        await _repository.AddAsync(_run);
        var item = Assert.Single((await reader.ReadAsync(new())).Items);
        Assert.Equal(_run.Id, item.Id);
        Assert.False(item.HasMeasurements);
        Assert.False(item.IsSuccessful);
        var other = new InMemoryTestRunHistoryReader(new InMemoryTestRunRepository());
        Assert.Empty((await other.ReadAsync(new())).Items);
    }

    /// <summary>Exact device matching and inclusive instant bounds retain original offsets and tick precision.</summary>
    [Fact]
    public async Task History_FiltersBeforeCountingAndPreservesOffsets()
    {
        var service = new GetTestRunHistoryService(new InMemoryTestRunHistoryReader(_repository));
        var start = DateTimeOffset.UnixEpoch.AddTicks(7);
        var end = start.AddHours(1);
        var first = new TestRun("  Sensor  ", start.ToOffset(TimeSpan.FromHours(5)));
        var last = new TestRun("Sensor", end.ToOffset(TimeSpan.FromHours(-4)));
        await _repository.AddAsync(first);
        await _repository.AddAsync(last);
        await _repository.AddAsync(new("Sensor", start.AddTicks(-1)));
        await _repository.AddAsync(new("Sensor", end.AddTicks(1)));
        await _repository.AddAsync(new("sensor", start));
        await _repository.AddAsync(new("Sensor A", end));

        var page = await service.ExecuteAsync(new(" Sensor ", start, end));
        Assert.Equal(2L, page.TotalCount);
        Assert.Equal(new[] { last.Id, first.Id }, page.Items.Select(item => item.Id));
        Assert.True(last.StartedAt.EqualsExact(page.Items[0].StartedAt));
        Assert.True(first.StartedAt.EqualsExact(page.Items[1].StartedAt));
        Assert.All(page.Items, item => Assert.Equal("Sensor", item.DeviceId));
        Assert.Equal(3L, (await service.ExecuteAsync(new("Sensor", StartedAtFrom: start))).TotalCount);
        Assert.Equal(3L, (await service.ExecuteAsync(new("Sensor", StartedAtTo: end))).TotalCount);
        Assert.Empty((await service.ExecuteAsync(new("SENSOR"))).Items);
    }

    /// <summary>Equal instants use Guid.CompareTo order across page boundaries regardless of insertion order.</summary>
    [Fact]
    public async Task History_PagesStableTiesAndHandlesExtremeOffsets()
    {
        var reader = new InMemoryTestRunHistoryReader(_repository);
        var time = DateTimeOffset.UnixEpoch;
        var ids = Enumerable.Range(1, 27).Select(i => new Guid(i * 255, 0, 0, new byte[8])).ToArray();
        foreach (var id in ids.Reverse())
            await _repository.AddAsync(TestRun.Restore(id, "A",
                time.ToOffset(TimeSpan.FromHours(id == ids[25] ? 2 : -2))));

        var first = await reader.ReadAsync(new());
        var second = await reader.ReadAsync(new(PageNumber: 2));
        Assert.Equal(ids.Take(25), first.Items.Select(item => item.Id));
        Assert.Equal(ids.Skip(25), second.Items.Select(item => item.Id));
        Assert.Equal((2, 25, 27L), (second.PageNumber, second.PageSize, second.TotalCount));
        foreach (var number in new[] { 3, int.MaxValue })
        {
            var page = await reader.ReadAsync(new(PageNumber: number, PageSize: 100));
            Assert.True(page.Items.IsEmpty);
            Assert.Equal((number, 100, 27L), (page.PageNumber, page.PageSize, page.TotalCount));
        }
    }

    /// <summary>A history read waits for an append and its status stays detached from later changes.</summary>
    [Fact]
    public async Task History_WaitsForWriterAndReturnsImmutableStatus()
    {
        var reader = new InMemoryTestRunHistoryReader(_repository);
        var passing = new Measurement("Voltage", 5, "V", new MeasurementRange(4, 6));
        Task<TestRunHistoryPage>? pending = null;
        await WhileRunIsBusyAsync(() =>
        {
            pending = reader.ReadAsync(new());
            Assert.False(pending.IsCompleted);
            return Task.CompletedTask;
        }, run => run.AddMeasurement(passing));

        var snapshot = await pending!.WaitAsync(Timeout);
        await new AddMeasurementService(_repository).ExecuteAsync(_run.Id, "Voltage", 7, "V", 4, 6).WaitAsync(Timeout);
        var earlier = Assert.Single(snapshot.Items);
        Assert.True(earlier.HasMeasurements);
        Assert.True(earlier.IsSuccessful);
        var current = Assert.Single((await reader.ReadAsync(new()).WaitAsync(Timeout)).Items);
        Assert.True(current.HasMeasurements);
        Assert.False(current.IsSuccessful);
    }

    /// <summary>Cancellation while waiting leaves the writer's gate intact and off-page runs remain accessible.</summary>
    [Fact]
    public async Task History_CancelsWaitWithoutHoldingOtherGates()
    {
        var reader = new InMemoryTestRunHistoryReader(_repository);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(new(), new(true)));
        var newer = new TestRun("Other", _run.StartedAt.AddTicks(1));
        await _repository.AddAsync(newer);
        await WhileRunIsBusyAsync(async () =>
        {
            using var source = new CancellationTokenSource();
            var pending = reader.ReadAsync(new(), source.Token);
            Assert.False(pending.IsCompleted);
            var first = await reader.ReadAsync(new(PageSize: 1)).WaitAsync(Timeout);
            Assert.Equal(newer.Id, Assert.Single(first.Items).Id);
            source.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
            using var retry = new CancellationTokenSource();
            var blocked = reader.ReadAsync(new(), retry.Token);
            Assert.False(blocked.IsCompleted);
            retry.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked.WaitAsync(Timeout));
        });
        Assert.Equal(2L, (await reader.ReadAsync(new()).WaitAsync(Timeout)).TotalCount);
    }

    /// <summary>Every run counts once, including runs beyond the history page limit.</summary>
    [Theory]
    [InlineData(0, 0, 0, null)]
    [InlineData(0, 0, 3, null)]
    [InlineData(2, 0, 0, 100d)]
    [InlineData(0, 2, 0, 0d)]
    [InlineData(1, 2, 101, 1d / 3 * 100d)]
    public async Task Analytics_CountsAllMatchingRuns(int passing, int failing, int empty, double? rate)
    {
        var reader = new InMemoryTestRunAnalyticsReader(_repository);
        var total = passing + failing + empty;
        for (var i = 0; i < total; i++)
        {
            var run = new TestRun("Sensor", DateTimeOffset.UnixEpoch);
            if (i < passing + failing)
            {
                var range = new MeasurementRange(4, 6);
                run.AddMeasurement(new Measurement("Voltage", 4, "V", range));
                run.AddMeasurement(new Measurement("Voltage", i < passing ? 6 : 7, "V", range));
            }
            await _repository.AddAsync(run);
        }

        var result = await reader.ReadAsync(new());
        Assert.Equal(new TestRunAnalyticsResult(total, passing, failing, empty, passing + failing, rate), result);
    }

    /// <summary>Only exact device matches within the inclusive instant interval contribute to totals.</summary>
    [Fact]
    public async Task Analytics_FiltersByDeviceAndInstant()
    {
        var service = new GetTestRunAnalyticsService(new InMemoryTestRunAnalyticsReader(_repository));
        var start = DateTimeOffset.UnixEpoch.AddTicks(7);
        var end = start.AddTicks(1);
        await _repository.AddAsync(new("Sensor", start.ToOffset(TimeSpan.FromHours(5))));
        await _repository.AddAsync(new("Sensor", end.ToOffset(TimeSpan.FromHours(-4))));
        await _repository.AddAsync(new("sensor", start));
        await _repository.AddAsync(new("Sensor A", end));
        await _repository.AddAsync(new("Sensor", start.AddTicks(-1)));
        await _repository.AddAsync(new("Sensor", end.AddTicks(1)));

        var result = await service.ExecuteAsync(new(" Sensor ", start, end));
        Assert.Equal(new TestRunAnalyticsResult(2, 0, 0, 2, 0, null), result);
        Assert.Equal(3L, (await service.ExecuteAsync(new("Sensor", StartedAtFrom: start))).TotalRuns);
        Assert.Equal(3L, (await service.ExecuteAsync(new("Sensor", StartedAtTo: end))).TotalRuns);
        Assert.Equal(4L, (await service.ExecuteAsync(new(StartedAtFrom: start, StartedAtTo: end))).TotalRuns);
        Assert.Equal(0L, (await service.ExecuteAsync(new("SENSOR"))).TotalRuns);
    }

    /// <summary>A pending read observes the completed append and leaves the shared run unchanged.</summary>
    [Fact]
    public async Task Analytics_WaitsForWriterAndReflectsLaterChangesOnNextRead()
    {
        var reader = new InMemoryTestRunAnalyticsReader(_repository);
        var reading = new Measurement("Voltage", 5, "V", new MeasurementRange(4, 6));
        Task<TestRunAnalyticsResult>? pending = null;
        await WhileRunIsBusyAsync(() =>
        {
            pending = reader.ReadAsync(new());
            Assert.False(pending.IsCompleted);
            return Task.CompletedTask;
        }, run => run.AddMeasurement(reading));

        var first = await pending!.WaitAsync(Timeout);
        Assert.Same(reading, Assert.Single(_run.Measurements));
        await new AddMeasurementService(_repository).ExecuteAsync(_run.Id, "Voltage", 7, "V", 4, 6).WaitAsync(Timeout);
        var latest = await reader.ReadAsync(new()).WaitAsync(Timeout);
        Assert.Equal(new TestRunAnalyticsResult(1, 1, 0, 0, 1, 100d), first);
        Assert.Equal(new TestRunAnalyticsResult(1, 0, 1, 0, 1, 0d), latest);
        Assert.Equal(2, _run.MeasurementCount);
    }

    /// <summary>Cancellation skips pending classifications and cannot release another caller's gate.</summary>
    [Fact]
    public async Task Analytics_CancelsWaitAndLeavesRepositoryUsable()
    {
        var reader = new InMemoryTestRunAnalyticsReader(_repository);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(new(), new(true)));
        await _repository.AddAsync(new("Other", DateTimeOffset.UnixEpoch));
        await WhileRunIsBusyAsync(async () =>
        {
            using var source = new CancellationTokenSource();
            var pending = reader.ReadAsync(new(), source.Token);
            Assert.False(pending.IsCompleted);
            var independent = await reader.ReadAsync(new("Other")).WaitAsync(Timeout);
            Assert.Equal(1L, independent.TotalRuns);
            source.Cancel();
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
            Assert.Equal(source.Token, error.CancellationToken);

            using var retry = new CancellationTokenSource();
            var blocked = reader.ReadAsync(new(_run.DeviceId), retry.Token);
            Assert.False(blocked.IsCompleted);
            retry.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked.WaitAsync(Timeout));
        });
        Assert.Equal(2L, (await reader.ReadAsync(new()).WaitAsync(Timeout)).TotalRuns);
    }

    private async Task WhileRunIsBusyAsync(Func<Task> probe, Action<TestRun>? beforeRelease = null)
    {
        await _repository.AddAsync(_run);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() => _repository.MutateAsync(_run.Id, run =>
        {
            entered.SetResult();
            if (!release.Wait(Timeout + Timeout))
                throw new TimeoutException("The test did not release the active mutation.");
            beforeRelease?.Invoke(run);
            return run.DeviceId;
        }));

        try
        {
            await entered.Task.WaitAsync(Timeout);
            await probe();
        }
        finally
        {
            release.Set();
            await holder.WaitAsync(Timeout);
        }
    }
}
