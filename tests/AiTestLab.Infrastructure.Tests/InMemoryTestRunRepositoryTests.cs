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
}
