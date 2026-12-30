using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies measurement recording through the repository contract.</summary>
public class AddMeasurementServiceTests
{
    private readonly FakeRepository _repository = new();

    /// <summary>A repository is required to locate the target run.</summary>
    [Fact]
    public void Constructor_RejectsNullRepository() =>
        Assert.Throws<ArgumentNullException>("repository", () => new AddMeasurementService(null!));

    /// <summary>The returned observation is visible through a subsequent lookup.</summary>
    [Fact]
    public async Task ExecuteAsync_AppendsAndReturnsTheSameMeasurement()
    {
        var service = new AddMeasurementService(_repository);
        var id = _repository.Run.Id;
        var result = await service.ExecuteAsync(id, " Voltage ", 5.1, " V ", 4.9, 5.2);

        Assert.NotNull(result);
        Assert.Equal("Voltage", result.Type);
        Assert.Equal(5.1, result.Value);
        Assert.Equal("V", result.Unit);
        Assert.Equal(new MeasurementRange(4.9, 5.2), result.AllowedRange);
        Assert.True(result.IsWithinRange);
        var stored = await _repository.GetByIdAsync(id);
        Assert.NotNull(stored);
        Assert.Same(result, Assert.Single(stored.Measurements));
        Assert.True(stored.IsSuccessful);
    }

    /// <summary>Failed readings remain available alongside earlier observations.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    public async Task ExecuteAsync_RetainsOutOfRangeReadings(double value)
    {
        var service = new AddMeasurementService(_repository);
        var run = _repository.Run;
        var first = await service.ExecuteAsync(run.Id, "Voltage", 5, "V", 4, 6);
        var result = await service.ExecuteAsync(run.Id, "Voltage", value, "V", 4, 6);

        Assert.NotNull(result);
        Assert.False(result.IsWithinRange);
        Assert.False(run.IsSuccessful);
        Assert.Collection(run.Measurements, item => Assert.Same(first, item), item => Assert.Same(result, item));
    }

    /// <summary>A missing ID leaves the existing run untouched.</summary>
    [Fact]
    public async Task ExecuteAsync_ReturnsNullForMissingRun()
    {
        var service = new AddMeasurementService(_repository);
        var result = await service.ExecuteAsync(Guid.NewGuid(), "Voltage", 5, "V", 4, 6);

        Assert.Null(result);
        Assert.Empty(_repository.Run.Measurements);
    }

    /// <summary>Domain validation errors propagate without appending a partial measurement.</summary>
    [Theory]
    [InlineData(" ", 5, "V", 4, 6, "type")]
    [InlineData("Voltage", 5, "", 4, 6, "unit")]
    [InlineData("Voltage", double.NaN, "V", 4, 6, "value")]
    [InlineData("Voltage", 5, "V", 6, 4, "min")]
    [InlineData("Voltage", 5, "V", double.NegativeInfinity, 6, "min")]
    [InlineData("Voltage", 5, "V", 4, double.PositiveInfinity, "max")]
    public async Task ExecuteAsync_PropagatesValidationErrors(
        string type, double value, string unit, double min, double max, string parameter)
    {
        var service = new AddMeasurementService(_repository);
        var error = await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            service.ExecuteAsync(_repository.Run.Id, type, value, unit, min, max));

        Assert.Equal(parameter, error.ParamName);
        Assert.Empty(_repository.Run.Measurements);
    }

    /// <summary>The caller's token reaches the repository and cancellation prevents mutation.</summary>
    [Fact]
    public async Task ExecuteAsync_ForwardsCancellation()
    {
        var service = new AddMeasurementService(_repository);
        var token = new CancellationToken(true);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ExecuteAsync(_repository.Run.Id, "Voltage", 5, "V", 4, 6, token));

        Assert.Equal(token, _repository.MutationToken);
        Assert.Equal(token, error.CancellationToken);
        Assert.Empty(_repository.Run.Measurements);
    }

    private sealed class FakeRepository : ITestRunRepository
    {
        internal TestRun Run { get; } = new("Device A", DateTimeOffset.UnixEpoch);
        internal CancellationToken MutationToken { get; private set; }

        /// <inheritdoc />
        public Task<TResult?> MutateAsync<TResult>(
            Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
            where TResult : class
        {
            MutationToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(id == Run.Id ? mutation(Run) : null);
        }

        /// <inheritdoc />
        public Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(id == Run.Id ? Run : null);
        }

        /// <inheritdoc />
        public Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Adding a measurement must never create a run.");
    }
}
