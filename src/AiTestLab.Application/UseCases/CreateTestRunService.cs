using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;

namespace AiTestLab.Application.UseCases;

/// <summary>Creates a test run and saves it through the supplied repository.</summary>
public sealed class CreateTestRunService
{
    private readonly ITestRunRepository _repository;

    /// <summary>Initializes the service with the repository that stores new runs.</summary>
    /// <param name="repository">The repository responsible for saving each run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="repository"/> is null.</exception>
    public CreateTestRunService(ITestRunRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <summary>Creates an empty test run and waits for the repository to save it.</summary>
    /// <param name="deviceId">The device identifier validated and trimmed by the domain.</param>
    /// <param name="startedAt">The start time, including its original offset.</param>
    /// <param name="cancellationToken">A token passed to the repository to cancel the save.</param>
    /// <returns>A task that yields the new run after the repository accepts it.</returns>
    /// <remarks>Repository exceptions propagate to the caller. Storage durability depends on the repository.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="deviceId"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="deviceId"/> is empty or contains only whitespace.</exception>
    /// <exception cref="OperationCanceledException">The repository canceled the save.</exception>
    public async Task<TestRun> ExecuteAsync(
        string deviceId, DateTimeOffset startedAt, CancellationToken cancellationToken = default)
    {
        var run = new TestRun(deviceId, startedAt);
        await _repository.AddAsync(run, cancellationToken);
        return run;
    }
}
