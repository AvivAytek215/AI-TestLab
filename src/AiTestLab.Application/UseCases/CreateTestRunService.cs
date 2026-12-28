using AiTestLab.Domain.Entities;

namespace AiTestLab.Application.UseCases;

/// <summary>Creates test runs in memory without persisting them.</summary>
public sealed class CreateTestRunService
{
    /// <summary>Creates an empty test run for the specified device.</summary>
    /// <param name="deviceId">The device identifier, trimmed by the domain constructor.</param>
    /// <param name="startedAt">The start time and its original offset.</param>
    /// <returns>A new <see cref="TestRun"/> with a unique identifier and no measurements.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="deviceId"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="deviceId"/> is empty or contains only whitespace.</exception>
    public TestRun Execute(string deviceId, DateTimeOffset startedAt) => new(deviceId, startedAt);
}
