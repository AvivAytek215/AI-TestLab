namespace AiTestLab.Domain.ValueObjects;

/// <summary>Represents a closed interval of finite measurement values.</summary>
public sealed record MeasurementRange
{
    /// <summary>Gets the inclusive lower bound.</summary>
    public double Min { get; }

    /// <summary>Gets the inclusive upper bound.</summary>
    public double Max { get; }

    /// <summary>Creates a range. Equal bounds define a single accepted value.</summary>
    /// <param name="min">The finite lower bound.</param>
    /// <param name="max">The finite upper bound.</param>
    /// <exception cref="ArgumentOutOfRangeException">Either bound is NaN or infinite.</exception>
    /// <exception cref="ArgumentException"><paramref name="min"/> exceeds <paramref name="max"/>.</exception>
    public MeasurementRange(double min, double max)
    {
        if (!double.IsFinite(min))
            throw new ArgumentOutOfRangeException(nameof(min), min, "The minimum must be finite.");

        if (!double.IsFinite(max))
            throw new ArgumentOutOfRangeException(nameof(max), max, "The maximum must be finite.");

        if (min > max)
            throw new ArgumentException("The minimum cannot exceed the maximum.", nameof(min));

        Min = min;
        Max = max;
    }

    /// <summary>Checks whether a measurement lies within the inclusive bounds.</summary>
    /// <param name="value">The measurement to check.</param>
    /// <returns>True for values from Min through Max, including both bounds.
    /// Returns false for NaN, infinities, and values outside the range.</returns>
    public bool Contains(double value) => value >= Min && value <= Max;
}
