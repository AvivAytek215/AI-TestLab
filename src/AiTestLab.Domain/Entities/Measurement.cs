using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Domain.Entities;

/// <summary>Represents one recorded reading and the limits used to evaluate it.</summary>
public sealed class Measurement
{
    /// <summary>Gets the unique identifier of this reading.</summary>
    public Guid Id { get; }

    /// <summary>Gets the trimmed name of the measured quantity.</summary>
    public string Type { get; }

    /// <summary>Gets the finite reading, even when it falls outside the allowed range.</summary>
    public double Value { get; }

    /// <summary>Gets the trimmed unit shared by the reading and its limits.</summary>
    public string Unit { get; }

    /// <summary>Gets the inclusive limits for this reading.</summary>
    public MeasurementRange AllowedRange { get; }

    /// <summary>Gets whether the reading meets both limits, including equality at either limit.</summary>
    public bool IsWithinRange => AllowedRange.Contains(Value);

    /// <summary>Records a measurement, preserving out-of-range readings for diagnosis.</summary>
    /// <param name="type">The measured quantity, such as voltage.</param>
    /// <param name="value">The finite value observed.</param>
    /// <param name="unit">The unit of measurement, such as V.</param>
    /// <param name="allowedRange">The acceptance limits expressed in the same unit.</param>
    /// <exception cref="ArgumentNullException">The type, unit, or allowed range is null.</exception>
    /// <exception cref="ArgumentException">The type or unit is empty or contains only whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The reading is NaN or infinite.</exception>
    public Measurement(string type, double value, string unit, MeasurementRange allowedRange)
        : this(Guid.NewGuid(), type, value, unit, allowedRange)
    {
    }

    /// <summary>Restores an observation with its original identity, reading and limits.</summary>
    /// <param name="id">The original measurement identifier.</param>
    /// <param name="type">The measured quantity.</param>
    /// <param name="value">The finite reading, including values outside the limits.</param>
    /// <param name="unit">The unit shared by the reading and its limits.</param>
    /// <param name="allowedRange">The original inclusive limits.</param>
    /// <returns>The restored measurement with trimmed type and unit.</returns>
    /// <exception cref="ArgumentNullException">The type, unit or range is null.</exception>
    /// <exception cref="ArgumentException">The ID is empty or the type or unit is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The reading is not finite.</exception>
    public static Measurement Restore(Guid id, string type, double value, string unit, MeasurementRange allowedRange) =>
        new(id, type, value, unit, allowedRange);

    private Measurement(Guid id, string type, double value, string unit, MeasurementRange allowedRange)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("The identifier cannot be empty.", nameof(id));

        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        ArgumentNullException.ThrowIfNull(allowedRange);

        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, "The measurement value must be finite.");

        Id = id;
        Type = type.Trim();
        Value = value;
        Unit = unit.Trim();
        AllowedRange = allowedRange;
    }
}
