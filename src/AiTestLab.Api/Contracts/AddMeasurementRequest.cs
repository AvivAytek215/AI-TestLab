using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace AiTestLab.Api.Contracts;

/// <summary>Specifies a reading and its inclusive limits in the same unit.</summary>
[JsonNumberHandling(JsonNumberHandling.Strict)]
public sealed class AddMeasurementRequest : IValidatableObject
{
    /// <summary>Gets the name of the measured quantity.</summary>
    [Required]
    public required string Type { get; init; }

    /// <summary>Gets the observed reading.</summary>
    public required double Value { get; init; }

    /// <summary>Gets the unit shared by the reading and its limits.</summary>
    [Required]
    public required string Unit { get; init; }

    /// <summary>Gets the inclusive lower limit.</summary>
    public required double AllowedMin { get; init; }

    /// <summary>Gets the inclusive upper limit.</summary>
    public required double AllowedMax { get; init; }

    /// <summary>Rejects non-finite numbers and reversed limits before storage access.</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!double.IsFinite(Value))
            yield return new ValidationResult("The reading must be finite.", ["value"]);
        if (!double.IsFinite(AllowedMin))
            yield return new ValidationResult("The minimum must be finite.", ["allowedMin"]);
        if (!double.IsFinite(AllowedMax))
            yield return new ValidationResult("The maximum must be finite.", ["allowedMax"]);
        if (AllowedMin > AllowedMax)
            yield return new ValidationResult("The minimum cannot exceed the maximum.", ["allowedMin"]);
    }
}
