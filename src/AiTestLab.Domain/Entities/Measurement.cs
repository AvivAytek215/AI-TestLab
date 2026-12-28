using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Domain.Entities;

/// <summary>Represents one recorded reading and the limits used to evaluate it.</summary>
public sealed class Measurement
{
    /// <summary>Gets the unique identifier generated for this reading.</summary>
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
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        ArgumentNullException.ThrowIfNull(allowedRange);

        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, "The measurement value must be finite.");

        Id = Guid.NewGuid();
        Type = type.Trim();
        Value = value;
        Unit = unit.Trim();
        AllowedRange = allowedRange;
    }
}
