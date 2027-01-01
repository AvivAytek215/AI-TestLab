using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Infrastructure.Persistence;

/// <summary>Converts complete test runs between domain objects and untracked persistence rows.</summary>
internal static class TestRunPersistenceMapper
{
    /// <summary>Copies a stable run and assigns positions in measurement insertion order.</summary>
    /// <param name="run">The run to copy while the caller prevents concurrent changes.</param>
    /// <returns>A new row graph with the original identifiers and exact start time.</returns>
    internal static TestRunRow ToRow(TestRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var row = new TestRunRow
        {
            Id = run.Id,
            DeviceId = run.DeviceId,
            StartedAtUtcTicks = run.StartedAt.UtcTicks,
            // DateTimeOffset guarantees whole minutes. Integer division preserves the sign exactly.
            StartedAtOffsetMinutes = checked((short)(run.StartedAt.Offset.Ticks / TimeSpan.TicksPerMinute))
        };

        foreach (var reading in run.Measurements)
        {
            row.Measurements.Add(ToRow(run.Id, reading, row.Measurements.Count));
        }

        return row;
    }

    /// <summary>Copies one reading at its assigned insertion position.</summary>
    internal static MeasurementRow ToRow(Guid runId, Measurement reading, int position) => new()
    {
        TestRunId = runId,
        Id = reading.Id,
        Position = position,
        Type = reading.Type,
        Value = reading.Value,
        Unit = reading.Unit,
        AllowedMin = reading.AllowedRange.Min,
        AllowedMax = reading.AllowedRange.Max
    };

    /// <summary>Restores a run and replays all readings in contiguous zero-based position order.</summary>
    /// <param name="row">The run row with its complete measurement collection loaded.</param>
    /// <returns>A validated aggregate independent of the supplied rows.</returns>
    /// <exception cref="InvalidDataException">The stored aggregate is inconsistent or invalid.</exception>
    internal static TestRun ToDomain(TestRunRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        try
        {
            // Construct the UTC instant first. ToOffset validates both the offset and local tick bounds.
            var utc = new DateTimeOffset(row.StartedAtUtcTicks, TimeSpan.Zero);
            var startedAt = utc.ToOffset(TimeSpan.FromMinutes(row.StartedAtOffsetMinutes));
            var run = TestRun.Restore(row.Id, row.DeviceId, startedAt);
            if (run.DeviceId != row.DeviceId)
                throw new InvalidDataException("The stored device identifier is not normalized.");

            foreach (var item in row.Measurements.OrderBy(item => item.Position))
            {
                if (item.TestRunId != run.Id || item.Position != run.MeasurementCount)
                    throw new InvalidDataException($"Invalid run or position for measurement {item.Id}.");

                var range = new MeasurementRange(item.AllowedMin, item.AllowedMax);
                var reading = Measurement.Restore(item.Id, item.Type, item.Value, item.Unit, range);
                if (reading.Type != item.Type || reading.Unit != item.Unit)
                    throw new InvalidDataException($"Measurement {item.Id} has unnormalized labels.");

                run.AddMeasurement(reading);
            }

            return run;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException($"Cannot restore test run {row.Id}.", error);
        }
    }
}
