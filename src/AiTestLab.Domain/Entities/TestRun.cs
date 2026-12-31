namespace AiTestLab.Domain.Entities;

/// <summary>Groups measurements from one test of a device and evaluates their combined result.</summary>
public sealed class TestRun
{
    private readonly List<Measurement> _measurements = [];

    /// <summary>Gets the unique identifier of this run.</summary>
    public Guid Id { get; }

    /// <summary>Gets the device identifier with surrounding whitespace removed.</summary>
    public string DeviceId { get; }

    /// <summary>Gets the start time with the original offset supplied by the caller.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>Gets a live, read-only view of the measurements in insertion order.</summary>
    public IReadOnlyList<Measurement> Measurements { get; }

    /// <summary>Gets whether the run contains at least one measurement.</summary>
    public bool HasMeasurements => MeasurementCount > 0;

    /// <summary>Gets the number of measurements recorded in this run.</summary>
    public int MeasurementCount => _measurements.Count;

    /// <summary>Gets whether the run has at least one reading and all readings meet their limits.</summary>
    public bool IsSuccessful => HasMeasurements && _measurements.All(m => m.IsWithinRange);

    /// <summary>Creates an empty test run for a device.</summary>
    /// <param name="deviceId">The identifier of the device under test.</param>
    /// <param name="startedAt">The time the test began.</param>
    /// <exception cref="ArgumentNullException">The device identifier is null.</exception>
    /// <exception cref="ArgumentException">The device identifier is empty or contains only whitespace.</exception>
    public TestRun(string deviceId, DateTimeOffset startedAt)
        : this(Guid.NewGuid(), deviceId, startedAt)
    {
    }

    /// <summary>Restores an empty run with its original identity and start time.</summary>
    /// <param name="id">The original run identifier.</param>
    /// <param name="deviceId">The device identifier, trimmed during restoration.</param>
    /// <param name="startedAt">The original start time, including its offset.</param>
    /// <returns>A run ready for ordered replay through <see cref="AddMeasurement"/>.</returns>
    /// <exception cref="ArgumentNullException">The device identifier is null.</exception>
    /// <exception cref="ArgumentException">The ID is empty or the device identifier is blank.</exception>
    public static TestRun Restore(Guid id, string deviceId, DateTimeOffset startedAt) =>
        new(id, deviceId, startedAt);

    private TestRun(Guid id, string deviceId, DateTimeOffset startedAt)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("The identifier cannot be empty.", nameof(id));

        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        Id = id;
        DeviceId = deviceId.Trim();
        StartedAt = startedAt;
        Measurements = _measurements.AsReadOnly();
    }

    /// <summary>Records a measurement, including readings outside their allowed range.</summary>
    /// <param name="measurement">The observation to append to this run.</param>
    /// <exception cref="ArgumentNullException">The measurement is null.</exception>
    /// <exception cref="InvalidOperationException">This run already contains the measurement ID.</exception>
    public void AddMeasurement(Measurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);

        if (_measurements.Any(existing => existing.Id == measurement.Id))
            throw new InvalidOperationException("This run already contains a measurement with the same ID.");

        _measurements.Add(measurement);
    }
}
