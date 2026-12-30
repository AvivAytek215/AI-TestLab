using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies that creation succeeds only after the injected repository saves the run.</summary>
public class CreateTestRunServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 30, 0, TimeSpan.FromHours(2));
    private readonly FakeRepository _repository = new();

    /// <summary>The service requires a repository at construction.</summary>
    [Fact]
    public void Constructor_RejectsNullRepository()
    {
        Assert.Throws<ArgumentNullException>("repository", () => new CreateTestRunService(null!));
    }

    /// <summary>The result is the exact run saved once by the injected repository.</summary>
    [Fact]
    public async Task ExecuteAsync_SavesEmptyRunWithOriginalTimeAndTrimmedDeviceId()
    {
        var service = new CreateTestRunService(_repository);

        var run = await service.ExecuteAsync("  Sensor A\t", Start);

        Assert.Same(run, Assert.Single(_repository.Saved));
        Assert.NotEqual(Guid.Empty, run.Id);
        Assert.Empty(run.Measurements);
        Assert.False(run.IsSuccessful);
        Assert.Equal("Sensor A", run.DeviceId);
        Assert.True(Start.EqualsExact(run.StartedAt));
    }

    /// <summary>Identical requests save two independent runs.</summary>
    [Fact]
    public async Task ExecuteAsync_SavesDistinctIdentities()
    {
        var service = new CreateTestRunService(_repository);

        var first = await service.ExecuteAsync("Sensor A", Start);
        var second = await service.ExecuteAsync("Sensor A", Start);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Same(first, await _repository.GetByIdAsync(first.Id));
        Assert.Same(second, await _repository.GetByIdAsync(second.Id));
    }

    /// <summary>Null identifiers fail domain validation before the repository is called.</summary>
    [Fact]
    public async Task ExecuteAsync_RejectsNullDeviceIdBeforeSave()
    {
        var service = new CreateTestRunService(_repository);

        var error = await Assert.ThrowsAsync<ArgumentNullException>(() => service.ExecuteAsync(null!, Start));

        Assert.Equal("deviceId", error.ParamName);
        Assert.Equal(0, _repository.AddCalls);
    }

    /// <summary>Blank identifiers never reach storage.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task ExecuteAsync_RejectsBlankDeviceIdBeforeSave(string deviceId)
    {
        var service = new CreateTestRunService(_repository);

        var error = await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(deviceId, Start));

        Assert.Equal("deviceId", error.ParamName);
        Assert.Equal(0, _repository.AddCalls);
    }

    /// <summary>The caller cannot receive a run while storage is pending.</summary>
    [Fact]
    public async Task ExecuteAsync_WaitsForSave()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _repository.SaveCompletion = gate.Task;
        var service = new CreateTestRunService(_repository);

        var pending = service.ExecuteAsync("Sensor A", Start);
        Assert.False(pending.IsCompleted);
        Assert.Empty(_repository.Saved);

        gate.SetResult();
        var run = await pending;
        Assert.Same(run, Assert.Single(_repository.Saved));
    }

    /// <summary>Storage failures reach the caller unchanged.</summary>
    [Fact]
    public async Task ExecuteAsync_PropagatesRepositoryFailure()
    {
        var failure = new InvalidOperationException("Storage unavailable.");
        _repository.SaveCompletion = Task.FromException(failure);
        var service = new CreateTestRunService(_repository);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync("Sensor A", Start));

        Assert.Same(failure, error);
        Assert.Empty(_repository.Saved);
    }

    /// <summary>Canceling the caller's token interrupts a pending repository operation.</summary>
    [Fact]
    public async Task ExecuteAsync_ForwardsCancellationDuringSave()
    {
        using var source = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _repository.SaveCompletion = gate.Task;
        var service = new CreateTestRunService(_repository);

        var pending = service.ExecuteAsync("Sensor A", Start, source.Token);
        Assert.Equal(1, _repository.AddCalls);
        source.Cancel();
        gate.SetResult();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Empty(_repository.Saved);
    }

    private sealed class FakeRepository : ITestRunRepository
    {
        /// <inheritdoc />
        public Task<TResult?> MutateAsync<TResult>(
            Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
            where TResult : class => throw new NotSupportedException();

        internal List<TestRun> Saved { get; } = [];
        internal Task SaveCompletion { get; set; } = Task.CompletedTask;
        internal int AddCalls { get; private set; }

        /// <inheritdoc />
        public async Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default)
        {
            AddCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            await SaveCompletion.WaitAsync(cancellationToken);
            Saved.Add(testRun);
        }

        /// <inheritdoc />
        public Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Saved.SingleOrDefault(run => run.Id == id));
        }
    }
}
