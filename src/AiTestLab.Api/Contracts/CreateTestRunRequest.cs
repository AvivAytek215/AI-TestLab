using System.ComponentModel.DataAnnotations;

namespace AiTestLab.Api.Contracts;

/// <summary>Specifies the device and start time for a new test run.</summary>
public sealed class CreateTestRunRequest
{
    /// <summary>Gets the device identifier. The domain trims it and rejects blank identifiers.</summary>
    [Required(AllowEmptyStrings = true)]
    public required string DeviceId { get; init; }

    /// <summary>Gets the start time and offset supplied by the client.</summary>
    public required DateTimeOffset StartedAt { get; init; }
}
