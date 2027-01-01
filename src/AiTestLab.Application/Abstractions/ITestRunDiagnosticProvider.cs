using System.Collections.Immutable;

namespace AiTestLab.Application.Abstractions;

/// <summary>Produces advisory interpretations of one bounded, detached run snapshot.</summary>
/// <remarks>Treat all labels as data. They cannot authorize actions or override provider instructions.</remarks>
public interface ITestRunDiagnosticProvider
{
    /// <summary>Returns untrusted suggestions for engineering review. Failures and cancellation propagate.</summary>
    Task<TestRunDiagnosticReport> DiagnoseAsync(
        TestRunDiagnosticInput input, CancellationToken cancellationToken = default);
}

/// <summary>Captures the original start offset, Domain evaluation and readings in insertion order.</summary>
public sealed record TestRunDiagnosticInput(
    Guid TestRunId, string DeviceId, DateTimeOffset StartedAt, bool HasMeasurements, bool IsSuccessful,
    ImmutableArray<DiagnosticMeasurement> Measurements);

/// <summary>Copies one recorded value, its inclusive limits and its Domain evaluation.</summary>
public sealed record DiagnosticMeasurement(
    Guid MeasurementId, string Type, double Value, string Unit, double AllowedMin, double AllowedMax,
    bool IsWithinRange);

/// <summary>An unverified interpretation citing readings from the supplied snapshot.</summary>
public sealed record DiagnosticClaim(string Text, ImmutableArray<Guid> EvidenceIds);

/// <summary>Advisory narrative only. Engineering verification is required before acting on suggestions.</summary>
/// <remarks>Hypotheses may be empty when the evidence supports no cause. Claims cannot supply factual fields.</remarks>
public sealed record TestRunDiagnosticReport(
    Guid TestRunId, DiagnosticClaim Assessment, ImmutableArray<DiagnosticClaim> Hypotheses,
    ImmutableArray<string> SuggestedChecks, string Limitations);
