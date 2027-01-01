using AiTestLab.Application.Abstractions;

namespace AiTestLab.Application.UseCases;

/// <summary>Requests advisory diagnostics for one consistent run snapshot without persisting the report.</summary>
public sealed class DiagnoseTestRunService
{
    /// <summary>Maximum readings sent together. Larger runs are never sampled.</summary>
    public const int MaxMeasurements = 100;

    /// <summary>Maximum combined UTF-16 length of the device ID, measurement types and units.</summary>
    public const int MaxInputCharacters = 16_384;

    private readonly GetTestRunService _lookup;
    private readonly ITestRunDiagnosticProvider _provider;

    /// <summary>Uses the existing snapshot lookup and a provider independent of storage.</summary>
    public DiagnoseTestRunService(GetTestRunService lookup, ITestRunDiagnosticProvider provider)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(provider);
        _lookup = lookup;
        _provider = provider;
    }

    /// <summary>Reads one run and validates the provider's report against that same snapshot.</summary>
    /// <returns>Null for an unknown run, otherwise a report or the reason diagnostics were skipped.</returns>
    /// <exception cref="ArgumentException">The run identifier is empty.</exception>
    /// <exception cref="InvalidDataException">The report is incomplete or cites evidence outside the snapshot.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the operation.</exception>
    public async Task<DiagnosticResult?> ExecuteAsync(Guid testRunId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (testRunId == Guid.Empty)
            throw new ArgumentException("A run identifier is required.", nameof(testRunId));

        var run = await _lookup.ExecuteAsync(testRunId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (run is null)
            return null;
        if (!run.HasMeasurements)
            return new(DiagnosticStatus.InsufficientData, null);
        if (run.Measurements.Count > MaxMeasurements ||
            run.DeviceId.Length + run.Measurements.Sum(m => (long)m.Type.Length + m.Unit.Length) > MaxInputCharacters)
            return new(DiagnosticStatus.InputTooLarge, null);

        var input = new TestRunDiagnosticInput(run.Id, run.DeviceId, run.StartedAt, run.HasMeasurements,
            run.IsSuccessful, [.. run.Measurements.Select(m => new DiagnosticMeasurement(
                m.Id, m.Type, m.Value, m.Unit, m.AllowedRange.Min, m.AllowedRange.Max, m.IsWithinRange))]);
        cancellationToken.ThrowIfCancellationRequested();
        var report = await _provider.DiagnoseAsync(input, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Validate(report, input);
        return new(DiagnosticStatus.Completed, report);
    }

    private static void Validate(TestRunDiagnosticReport? report, TestRunDiagnosticInput input)
    {
        var ids = input.Measurements.Select(m => m.MeasurementId).ToHashSet();
        bool ValidClaim(DiagnosticClaim? claim) =>
            claim is not null && ValidText(claim.Text) && !claim.EvidenceIds.IsDefaultOrEmpty &&
            claim.EvidenceIds.Length <= ids.Count && claim.EvidenceIds.All(ids.Contains) &&
            claim.EvidenceIds.Distinct().Count() == claim.EvidenceIds.Length;

        if (report is null || report.TestRunId != input.TestRunId || !ValidClaim(report.Assessment) ||
            report.Hypotheses.IsDefault || report.Hypotheses.Length > 10 || !report.Hypotheses.All(ValidClaim) ||
            report.SuggestedChecks.IsDefaultOrEmpty || report.SuggestedChecks.Length > 10 ||
            !report.SuggestedChecks.All(ValidText) || !ValidText(report.Limitations))
            throw new InvalidDataException("The diagnostic report failed structural or evidence validation.");
    }

    private static bool ValidText(string? text) => text is { Length: <= 1000 } && !string.IsNullOrWhiteSpace(text);
}

/// <summary>Describes whether a known run could be diagnosed.</summary>
public enum DiagnosticStatus
{
    /// <summary>The provider returned a structurally valid advisory report.</summary>
    Completed,
    /// <summary>The run has no measurements.</summary>
    InsufficientData,
    /// <summary>The complete evidence exceeds the input budget.</summary>
    InputTooLarge
}

/// <summary>Contains a report only when the status is completed.</summary>
public sealed record DiagnosticResult(DiagnosticStatus Status, TestRunDiagnosticReport? Report);
