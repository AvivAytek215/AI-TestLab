using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies measurement summaries and the preservation of the captured domain evaluation.</summary>
public class TestRunAnalysisServiceTests
{
    private readonly TestRunAnalysisService _service = new();

    /// <summary>Analysis requires an existing snapshot.</summary>
    [Fact]
    public void Execute_RejectsNullSnapshot() =>
        Assert.Throws<ArgumentNullException>("snapshot", () => _service.Execute(null!));

    /// <summary>Empty, passing, mixed and failing runs retain their status and full percentage precision.</summary>
    [Theory]
    [InlineData(0, 0, 0d, new double[] { })]
    [InlineData(2, 0, 100d, new double[] { 4, 6 })]
    [InlineData(2, 1, 66.66666666666666, new double[] { 4, 7, 5 })]
    [InlineData(0, 2, 0d, new double[] { 3, 7 })]
    public void Execute_SummarizesReadings(
        int passed, int failed, double percentage, double[] values)
    {
        var run = new TestRun("Sensor A", DateTimeOffset.UnixEpoch);
        var range = new MeasurementRange(4, 6);
        foreach (var value in values)
            run.AddMeasurement(new Measurement("Voltage", value, "V", range));

        var snapshot = new TestRunSnapshot(
            run.Id, run.DeviceId, run.StartedAt, run.HasMeasurements, run.IsSuccessful,
            run.Measurements.ToArray());

        var result = _service.Execute(snapshot);

        Assert.Equal(run.Id, result.TestRunId);
        Assert.Equal(values.Length, result.TotalMeasurements);
        Assert.Equal(passed, result.PassedMeasurements);
        Assert.Equal(failed, result.FailedMeasurements);
        Assert.Equal(percentage, result.PassRatePercentage, 12);
        Assert.Equal(run.HasMeasurements, result.HasMeasurements);
        Assert.Equal(run.IsSuccessful, result.IsSuccessful);
    }
}
