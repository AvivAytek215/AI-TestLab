using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Application.UseCases;

/// <summary>Records a measurement on an existing test run.</summary>
/// <remarks>
/// The in-memory repository shares the mutable run by reference. A durable repository
/// will require an explicit update or save strategy.
/// </remarks>
public sealed class AddMeasurementService
{
    private readonly ITestRunRepository _repository;

    /// <summary>Initializes the service with the repository used to find test runs.</summary>
    /// <param name="repository">The repository containing the target runs.</param>
    /// <exception cref="ArgumentNullException"><paramref name="repository"/> is null.</exception>
    public AddMeasurementService(ITestRunRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <summary>Appends a reading to a run, including readings outside the allowed range.</summary>
    /// <param name="testRunId">The identifier of the existing run.</param>
    /// <param name="type">The measured quantity.</param>
    /// <param name="value">The observed reading.</param>
    /// <param name="unit">The unit shared by the reading and both limits.</param>
    /// <param name="allowedMin">The inclusive lower limit.</param>
    /// <param name="allowedMax">The inclusive upper limit.</param>
    /// <param name="cancellationToken">A token checked during lookup and before mutation.</param>
    /// <returns>The appended measurement, or <see langword="null"/> if the run does not exist.</returns>
    /// <exception cref="ArgumentNullException">The type or unit is null.</exception>
    /// <exception cref="ArgumentException">The type or unit is blank, or the limits are reversed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The reading or either limit is non-finite.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled before insertion.</exception>
    public async Task<Measurement?> ExecuteAsync(
        Guid testRunId,
        string type,
        double value,
        string unit,
        double allowedMin,
        double allowedMax,
        CancellationToken cancellationToken = default)
    {
        var run = await _repository.GetByIdAsync(testRunId, cancellationToken);
        if (run is null)
            return null;

        var range = new MeasurementRange(allowedMin, allowedMax);
        var measurement = new Measurement(type, value, unit, range);

        cancellationToken.ThrowIfCancellationRequested();
        run.AddMeasurement(measurement);
        return measurement;
    }
}
