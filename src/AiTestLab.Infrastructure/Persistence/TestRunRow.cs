namespace AiTestLab.Infrastructure.Persistence;

/// <summary>Stores a run's identity, device and exact start time with its original offset.</summary>
internal sealed class TestRunRow
{
    public Guid Id { get; set; }
    public required string DeviceId { get; set; }
    public long StartedAtUtcTicks { get; set; }
    public short StartedAtOffsetMinutes { get; set; }

    /// <summary>Gets the associated readings. Queries must explicitly order them by position.</summary>
    public ICollection<MeasurementRow> Measurements { get; } = new List<MeasurementRow>();
}
