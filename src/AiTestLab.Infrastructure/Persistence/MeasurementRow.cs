namespace AiTestLab.Infrastructure.Persistence;

/// <summary>Stores a reading, its zero-based position within the run and its inclusive limits.</summary>
internal sealed class MeasurementRow
{
    public Guid TestRunId { get; set; }
    public Guid Id { get; set; }
    public int Position { get; set; }
    public required string Type { get; set; }
    public required string Unit { get; set; }
    public double Value { get; set; }
    public double AllowedMin { get; set; }
    public double AllowedMax { get; set; }
}
