using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Domain.Tests;

/// <summary>Verifies test run identity, collection protection, and aggregate results.</summary>
public class TestRunTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 30, 0, TimeSpan.FromHours(2));

    private static Measurement Voltage(double value) => new("Voltage", value, "V", new MeasurementRange(4, 6));

    /// <summary>Identical device and time inputs still produce distinct runs.</summary>
    [Fact]
    public void Constructor_GeneratesIdsAndPreservesDeviceAndStartOffset()
    {
        var first = new TestRun("  Device A\t", Start);
        var second = new TestRun("Device A", Start);

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(Guid.Empty, second.Id);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("Device A", first.DeviceId);
        Assert.True(Start.EqualsExact(first.StartedAt));
    }

    /// <summary>A restored run retains its identity, offset and fractional ticks before replay.</summary>
    [Fact]
    public void Restore_PreservesOriginalRunAndStartsEmpty()
    {
        var original = new TestRun("Device A", Start.AddTicks(7));
        var run = TestRun.Restore(original.Id, " Device A ", original.StartedAt);

        Assert.Equal(original.Id, run.Id);
        Assert.Equal(original.DeviceId, run.DeviceId);
        Assert.True(original.StartedAt.EqualsExact(run.StartedAt));
        Assert.Empty(run.Measurements);
        Assert.False(run.HasMeasurements);
        Assert.False(run.IsSuccessful);
    }

    /// <summary>Restoration requires a nonempty identity and a device identifier.</summary>
    [Fact]
    public void Restore_RejectsEmptyIdAndNullDevice()
    {
        Assert.Throws<ArgumentException>("id", () => TestRun.Restore(Guid.Empty, "Device A", Start));
        Assert.Throws<ArgumentNullException>("deviceId", () => TestRun.Restore(Guid.NewGuid(), null!, Start));
    }

    /// <summary>Replay retains failed readings in order and rejects duplicate identities across instances.</summary>
    [Fact]
    public void Restore_ReplaysReadingsThroughAggregateRules()
    {
        var run = TestRun.Restore(Guid.NewGuid(), "Device A", Start);
        var view = run.Measurements;
        var limits = new MeasurementRange(4, 6);
        var first = Measurement.Restore(Guid.NewGuid(), "Voltage", 5, "V", limits);
        var failed = Measurement.Restore(Guid.NewGuid(), "Voltage", 7, "V", limits);
        var duplicate = Measurement.Restore(first.Id, "Voltage", 6, "V", limits);

        run.AddMeasurement(first);
        Assert.True(run.IsSuccessful);
        run.AddMeasurement(failed);
        Assert.False(failed.IsWithinRange);
        Assert.False(run.IsSuccessful);
        Assert.Throws<InvalidOperationException>(() => run.AddMeasurement(duplicate));
        Assert.Throws<ArgumentNullException>("measurement", () => run.AddMeasurement(null!));
        Assert.Collection(view, item => Assert.Same(first, item), item => Assert.Same(failed, item));
    }

    /// <summary>A device identifier is required.</summary>
    [Fact]
    public void Constructor_RejectsNullDeviceId()
    {
        Assert.Throws<ArgumentNullException>("deviceId", () => new TestRun(null!, Start));
    }

    /// <summary>Device identifiers must contain text.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void CreationAndRestoration_RejectBlankDeviceId(string deviceId)
    {
        Assert.Throws<ArgumentException>("deviceId", () => TestRun.Restore(Guid.NewGuid(), deviceId, Start));
        Assert.Throws<ArgumentException>("deviceId", () => new TestRun(deviceId, Start));
    }

    /// <summary>An empty run has no evidence of success.</summary>
    [Fact]
    public void NewRun_IsEmptyAndUnsuccessful()
    {
        var run = new TestRun("A", Start);

        Assert.Empty(run.Measurements);
        Assert.False(run.HasMeasurements);
        Assert.Equal(0, run.MeasurementCount);
        Assert.False(run.IsSuccessful);
    }

    /// <summary>Null input leaves the run unchanged.</summary>
    [Fact]
    public void AddMeasurement_RejectsNull()
    {
        var run = new TestRun("A", Start);

        Assert.Throws<ArgumentNullException>("measurement", () => run.AddMeasurement(null!));
        Assert.Empty(run.Measurements);
    }

    /// <summary>Separate observations with equal values remain distinct and ordered.</summary>
    [Fact]
    public void AddMeasurement_AppendsDistinctObservationsToLiveView()
    {
        var run = new TestRun("A", Start);
        var view = run.Measurements;
        var first = Voltage(5);
        var second = Voltage(5);

        run.AddMeasurement(first);
        Assert.True(run.HasMeasurements);
        Assert.True(run.IsSuccessful);
        run.AddMeasurement(second);

        Assert.Equal(2, run.MeasurementCount);
        Assert.Collection(view, item => Assert.Same(first, item), item => Assert.Same(second, item));
        Assert.True(run.IsSuccessful);
    }

    /// <summary>Duplicate rejection applies within one run and preserves the original reading.</summary>
    [Fact]
    public void AddMeasurement_RejectsDuplicateIdentityWithinRun()
    {
        var run = new TestRun("A", Start);
        var reading = Voltage(5);
        run.AddMeasurement(reading);

        Assert.Throws<InvalidOperationException>(() => run.AddMeasurement(reading));
        Assert.Same(reading, Assert.Single(run.Measurements));

        var other = new TestRun("B", Start);
        other.AddMeasurement(reading);
        Assert.Same(reading, Assert.Single(other.Measurements));
    }

    /// <summary>Collection casts cannot bypass the aggregate's validation.</summary>
    [Fact]
    public void Measurements_PreventsExternalMutation()
    {
        var run = new TestRun("A", Start);
        var reading = Voltage(5);
        run.AddMeasurement(reading);

        Assert.False(run.Measurements is List<Measurement>);
        var list = Assert.IsAssignableFrom<IList<Measurement>>(run.Measurements);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list.Add(Voltage(7)));
        Assert.Throws<NotSupportedException>(() => list[0] = Voltage(7));
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Same(reading, Assert.Single(run.Measurements));
    }

    /// <summary>Both inclusive limits pass until a failed reading changes the result.</summary>
    [Fact]
    public void IsSuccessful_RequiresEveryMeasurementToPass()
    {
        var run = new TestRun("A", Start);
        run.AddMeasurement(Voltage(4));
        run.AddMeasurement(Voltage(6));
        Assert.True(run.IsSuccessful);

        run.AddMeasurement(Voltage(7));
        Assert.False(run.IsSuccessful);

        run.AddMeasurement(Voltage(5));
        Assert.False(run.IsSuccessful);
        Assert.Equal(4, run.MeasurementCount);
    }

    /// <summary>A failed first reading counts toward the total.</summary>
    [Fact]
    public void OutOfRangeReading_IsRetainedAndFailsRun()
    {
        var run = new TestRun("A", Start);
        var low = Voltage(3);
        run.AddMeasurement(low);

        Assert.True(run.HasMeasurements);
        Assert.Same(low, Assert.Single(run.Measurements));
        Assert.False(run.IsSuccessful);
    }
}
