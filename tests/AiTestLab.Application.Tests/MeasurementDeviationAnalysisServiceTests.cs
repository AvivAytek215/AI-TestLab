using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies ordered deviation results and numeric limits for finite readings.</summary>
public class MeasurementDeviationAnalysisServiceTests
{
    private readonly MeasurementDeviationAnalysisService _service = new();

    /// <summary>Analysis requires an existing snapshot.</summary>
    [Fact]
    public void Execute_RejectsNullSnapshot() =>
        Assert.Throws<ArgumentNullException>("snapshot", () => _service.Execute(null!));

    /// <summary>An empty run produces no deviation results.</summary>
    [Fact]
    public void Execute_EmptyRunReturnsEmptyList() =>
        Assert.Empty(_service.Execute(Snapshot()));

    /// <summary>Passing readings and both inclusive boundaries have zero deviation, even for equal limits.</summary>
    [Theory]
    [InlineData(4, 4, 6)]
    [InlineData(5, 4, 6)]
    [InlineData(6, 4, 6)]
    [InlineData(5, 5, 5)]
    public void Execute_InRangeReturnsZero(double value, double min, double max)
    {
        var reading = Voltage(value, min, max);
        var result = Assert.Single(_service.Execute(Snapshot(reading)));
        Assert.Equal(new MeasurementDeviationResult(reading.Id, "Voltage", "V", true,
            DeviationDirection.None, 0, 0), result);
    }

    /// <summary>Mixed readings retain their identities, units, order and unrounded deviations.</summary>
    [Fact]
    public void Execute_PreservesOrderAndMeasuresFromViolatedLimit()
    {
        var high = Voltage(8, 4, 7);
        var pass = new Measurement("Current", 1, "A", new MeasurementRange(0, 2));
        var low = Voltage(-2, 4, 7);
        var snapshot = Snapshot(high, pass, low);

        var results = _service.Execute(snapshot);

        Assert.Equal(new MeasurementDeviationResult[]
        {
            new(high.Id, "Voltage", "V", false, DeviationDirection.AboveMaximum, 1, 100d / 3),
            new(pass.Id, "Current", "A", true, DeviationDirection.None, 0, 0),
            new(low.Id, "Voltage", "V", false, DeviationDirection.BelowMinimum, 6, 200)
        }, results);
        Assert.Equal(new[] { high, pass, low }, snapshot.Measurements);
    }

    /// <summary>Missing a single allowed value has a distance but no percentage.</summary>
    [Theory]
    [InlineData(3, DeviationDirection.BelowMinimum)]
    [InlineData(7, DeviationDirection.AboveMaximum)]
    public void Execute_ZeroWidthOutsideRangeReturnsNullPercentage(double value, DeviationDirection direction)
    {
        var result = Assert.Single(_service.Execute(Snapshot(Voltage(value, 5, 5))));
        Assert.False(result.IsWithinRange);
        Assert.Equal(direction, result.Direction);
        Assert.Equal(2d, result.AbsoluteDeviation);
        Assert.Null(result.DeviationPercentage);
    }

    /// <summary>Overflow in the distance, width or intermediate product need not invalidate the ratio.</summary>
    [Theory]
    [InlineData(double.MaxValue, -double.MaxValue, -double.MaxValue / 2, null, 300)]
    [InlineData(-double.MaxValue, -double.MaxValue / 2, double.MaxValue, double.MaxValue / 2, 100d / 3)]
    [InlineData(double.MaxValue, 0, double.MaxValue / 2, double.MaxValue / 2, 100)]
    public void Execute_RescalesExtremeInputs(double value, double min, double max, double? distance, double percentage)
    {
        var result = Assert.Single(_service.Execute(Snapshot(Voltage(value, min, max))));
        Assert.Equal(distance, result.AbsoluteDeviation);
        Assert.NotNull(result.DeviationPercentage);
        Assert.Equal(percentage, result.DeviationPercentage.Value, 10);
    }

    /// <summary>Percentage overflow or underflow leaves the finite distance intact.</summary>
    [Theory]
    [InlineData(double.MaxValue, -1, 0)]
    [InlineData(double.Epsilon, -double.MaxValue, 0)]
    public void Execute_UnrepresentablePercentageReturnsNull(double value, double min, double max)
    {
        var result = Assert.Single(_service.Execute(Snapshot(Voltage(value, min, max))));
        Assert.Equal(value, result.AbsoluteDeviation);
        Assert.Null(result.DeviationPercentage);
    }

    private static Measurement Voltage(double value, double min, double max) =>
        new("Voltage", value, "V", new MeasurementRange(min, max));

    private static TestRunSnapshot Snapshot(params Measurement[] readings)
    {
        var run = new TestRun("Sensor A", DateTimeOffset.UnixEpoch);
        foreach (var reading in readings)
            run.AddMeasurement(reading);

        return new TestRunSnapshot(run.Id, run.DeviceId, run.StartedAt, run.HasMeasurements,
            run.IsSuccessful, run.Measurements.ToArray());
    }
}
