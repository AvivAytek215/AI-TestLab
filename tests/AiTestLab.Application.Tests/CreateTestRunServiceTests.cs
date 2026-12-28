using AiTestLab.Application.UseCases;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies creation of independent runs and propagation of domain validation errors.</summary>
public class CreateTestRunServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 30, 0, TimeSpan.FromHours(2));
    private readonly CreateTestRunService _service = new();

    /// <summary>A new run starts without measurements.</summary>
    [Fact]
    public void Execute_CreatesEmptyRun()
    {
        var run = _service.Execute("Sensor A", Start);

        Assert.NotEqual(Guid.Empty, run.Id);
        Assert.Empty(run.Measurements);
        Assert.False(run.IsSuccessful);
    }

    /// <summary>The domain trims the identifier and preserves the exact start time and offset.</summary>
    [Fact]
    public void Execute_PreservesDeviceNameAndOriginalOffset()
    {
        var run = _service.Execute("  Sensor A\t", Start);

        Assert.Equal("Sensor A", run.DeviceId);
        Assert.True(Start.EqualsExact(run.StartedAt));
    }

    /// <summary>Identical requests create separate runs.</summary>
    [Fact]
    public void Execute_GeneratesDistinctIdentities()
    {
        var first = _service.Execute("Sensor A", Start);
        var second = _service.Execute("Sensor A", Start);

        Assert.NotEqual(first.Id, second.Id);
    }

    /// <summary>A null identifier propagates the domain argument name and exception type.</summary>
    [Fact]
    public void Execute_PropagatesNullDeviceIdError()
    {
        Assert.Throws<ArgumentNullException>("deviceId", () => _service.Execute(null!, Start));
    }

    /// <summary>Empty and whitespace-only identifiers fail domain validation.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Execute_PropagatesBlankDeviceIdError(string deviceId)
    {
        Assert.Throws<ArgumentException>("deviceId", () => _service.Execute(deviceId, Start));
    }
}
