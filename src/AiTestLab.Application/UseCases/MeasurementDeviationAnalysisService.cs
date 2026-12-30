using AiTestLab.Domain.Entities;

namespace AiTestLab.Application.UseCases;

/// <summary>Measures each reading's distance outside its allowed range without changing the snapshot.</summary>
public sealed class MeasurementDeviationAnalysisService
{
    /// <summary>Analyzes all readings in insertion order, including those within their limits.</summary>
    /// <param name="snapshot">The captured test run to analyze.</param>
    /// <returns>A read-only list of deviations, empty when the run has no readings.</returns>
    /// <exception cref="ArgumentNullException">The snapshot is null.</exception>
    public IReadOnlyList<MeasurementDeviationResult> Execute(TestRunSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Measurements.Select(Analyze).ToList().AsReadOnly();
    }

    private static MeasurementDeviationResult Analyze(Measurement reading)
    {
        var withinRange = reading.IsWithinRange;
        if (withinRange)
            return new(reading.Id, reading.Type, reading.Unit, withinRange, DeviationDirection.None, 0, 0);

        var range = reading.AllowedRange;
        var below = reading.Value < range.Min;
        var limit = below ? range.Min : range.Max;
        var distance = Math.Abs(reading.Value - limit);
        double? absolute = double.IsFinite(distance) ? distance : null;
        var width = range.Max - range.Min;

        // Halving both differences preserves their ratio when opposite extremes overflow subtraction.
        if (!double.IsFinite(distance) || !double.IsFinite(width))
        {
            distance = Math.Abs(reading.Value / 2 - limit / 2);
            width = range.Max / 2 - range.Min / 2;
        }

        return new(reading.Id, reading.Type, reading.Unit, withinRange,
            below ? DeviationDirection.BelowMinimum : DeviationDirection.AboveMaximum,
            absolute, Percentage(distance, width));
    }

    private static double? Percentage(double distance, double width)
    {
        if (width == 0)
            return null;

        // Multiply first to retain tiny ratios, but divide first if scaling would overflow.
        var scaled = 100 * distance;
        var percentage = double.IsFinite(scaled) ? scaled / width : distance / width * 100;
        return double.IsFinite(percentage) && percentage > 0 ? percentage : null;
    }
}

/// <summary>Identifies which inclusive limit, if any, the reading violates.</summary>
public enum DeviationDirection
{
    /// <summary>The reading is within the allowed range.</summary>
    None,
    /// <summary>The reading is below the lower limit.</summary>
    BelowMinimum,
    /// <summary>The reading is above the upper limit.</summary>
    AboveMaximum
}

/// <summary>Describes one reading's deviation in its original unit and as a percentage of range width.</summary>
/// <param name="MeasurementId">The recorded measurement identifier.</param>
/// <param name="Type">The measured quantity.</param>
/// <param name="Unit">The unit of the reading and its absolute deviation.</param>
/// <param name="IsWithinRange">The domain evaluation of the reading.</param>
/// <param name="Direction">The violated limit, if any.</param>
/// <param name="AbsoluteDeviation">Zero in range, otherwise the distance to the violated limit or null on overflow.</param>
/// <param name="DeviationPercentage">Zero in range. Outside the range, null for zero width, overflow or underflow to zero.</param>
public sealed record MeasurementDeviationResult(
    Guid MeasurementId,
    string Type,
    string Unit,
    bool IsWithinRange,
    DeviationDirection Direction,
    double? AbsoluteDeviation,
    double? DeviationPercentage);
