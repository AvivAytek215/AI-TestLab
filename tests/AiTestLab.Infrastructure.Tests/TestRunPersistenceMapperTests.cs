using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using AiTestLab.Infrastructure.Persistence;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Verifies conversion and corruption handling without a database or EF tracking.</summary>
public class TestRunPersistenceMapperTests
{
    /// <summary>Empty runs preserve every tick and their original signed offset, including date boundaries.</summary>
    [Theory]
    [InlineData(638800000000000007L, 345)]
    [InlineData(638800000000000009L, -210)]
    [InlineData(0L, 840)]
    [InlineData(3155378975999999999L, -840)]
    [InlineData(504000000000L, -840)]
    [InlineData(3155378471999999999L, 840)]
    public void RoundTrip_PreservesExactTime(long ticks, short minutes)
    {
        var start = new DateTimeOffset(ticks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(minutes));
        var run = new TestRun("Sensor", start);
        var row = TestRunPersistenceMapper.ToRow(run);
        Assert.Equal(ticks, row.StartedAtUtcTicks);
        Assert.Equal(minutes, row.StartedAtOffsetMinutes);

        var restored = TestRunPersistenceMapper.ToDomain(row);
        Assert.True(start.EqualsExact(restored.StartedAt));
        Assert.Equal(run.Id, restored.Id);
        Assert.Equal(run.DeviceId, restored.DeviceId);
        Assert.Empty(restored.Measurements);
        Assert.False(restored.IsSuccessful);
    }

    /// <summary>Positions restore insertion order even if the row collection arrives in reverse order.</summary>
    [Fact]
    public void RoundTrip_PreservesReadingsAndFailedEvaluation()
    {
        var run = new TestRun("Sensor", DateTimeOffset.UnixEpoch);
        run.AddMeasurement(new Measurement("Voltage", 4.25, "V", new MeasurementRange(4.25, 6)));
        run.AddMeasurement(new Measurement("Current", -3, "A", new MeasurementRange(0, 0)));
        var row = TestRunPersistenceMapper.ToRow(run);
        Assert.Equal(new[] { 0, 1 }, row.Measurements.Select(item => item.Position));
        Assert.All(row.Measurements, item => Assert.Equal(run.Id, item.TestRunId));
        var first = row.Measurements.First();
        row.Measurements.Remove(first);
        row.Measurements.Add(first);

        var restored = TestRunPersistenceMapper.ToDomain(row);
        Assert.Equal(2, restored.MeasurementCount);
        for (var i = 0; i < run.MeasurementCount; i++)
        {
            var expected = run.Measurements[i];
            var actual = restored.Measurements[i];
            Assert.Equal(expected.Id, actual.Id);
            Assert.Equal(expected.Type, actual.Type);
            Assert.Equal(expected.Unit, actual.Unit);
            Assert.Equal(expected.Value, actual.Value);
            Assert.Equal(expected.AllowedRange, actual.AllowedRange);
            Assert.Equal(expected.IsWithinRange, actual.IsWithinRange);
        }
        Assert.False(restored.IsSuccessful);
    }

    /// <summary>Negative, duplicate, missing first and skipped intermediate positions are invalid.</summary>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(0, 2)]
    public void ToDomain_RejectsInvalidPositions(int first, int second)
    {
        var row = CreateRow();
        row.Measurements.First().Position = first;
        row.Measurements.Last().Position = second;
        Assert.Throws<InvalidDataException>(() => TestRunPersistenceMapper.ToDomain(row));
    }

    /// <summary>Invalid UTC ticks, impossible local times and excessive offsets cannot be restored.</summary>
    [Theory]
    [InlineData(-1L, 1)]
    [InlineData(3155378976000000000L, -1)]
    [InlineData(0L, -1)]
    [InlineData(3155378975999999999L, 1)]
    [InlineData(638800000000000000L, 841)]
    [InlineData(638800000000000000L, -841)]
    public void ToDomain_RejectsImpossibleTimestamp(long ticks, short minutes)
    {
        var row = CreateRow();
        row.StartedAtUtcTicks = ticks;
        row.StartedAtOffsetMinutes = minutes;
        Assert.Throws<InvalidDataException>(() => TestRunPersistenceMapper.ToDomain(row));
    }

    /// <summary>Restoration rejects corrupt identities, labels, readings and limits without silently fixing rows.</summary>
    [Fact]
    public void ToDomain_RejectsCorruptAggregate()
    {
        AssertInvalid(row => row.Id = Guid.Empty);
        AssertInvalid(row => row.DeviceId = " Sensor ");
        AssertInvalid(row => row.Measurements.Last().Id = Guid.Empty);
        AssertInvalid(row => row.Measurements.Last().TestRunId = Guid.NewGuid());
        AssertInvalid(row => row.Measurements.Last().Id = row.Measurements.First().Id);
        AssertInvalid(row => row.Measurements.Last().Type = " Voltage");
        AssertInvalid(row => row.Measurements.Last().Unit = " ");
        AssertInvalid(row => row.Measurements.Last().Value = double.NaN);
        AssertInvalid(row => row.Measurements.Last().AllowedMin = double.NegativeInfinity);
        AssertInvalid(row => row.Measurements.Last().AllowedMax = double.PositiveInfinity);
        AssertInvalid(row => row.Measurements.Last().AllowedMax = 3);
    }

    private static void AssertInvalid(Action<TestRunRow> corrupt)
    {
        var row = CreateRow();
        corrupt(row);
        Assert.Throws<InvalidDataException>(() => TestRunPersistenceMapper.ToDomain(row));
    }

    private static TestRunRow CreateRow()
    {
        var run = new TestRun("Sensor", DateTimeOffset.UnixEpoch);
        var range = new MeasurementRange(4, 6);
        run.AddMeasurement(new Measurement("Voltage", 4, "V", range));
        run.AddMeasurement(new Measurement("Voltage", 6, "V", range));
        return TestRunPersistenceMapper.ToRow(run);
    }
}
