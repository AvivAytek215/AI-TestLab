using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Domain.Tests;

/// <summary>Verifies measurement identity, validation, and evaluation against acceptance limits.</summary>
public class MeasurementTests
{
    private static readonly MeasurementRange Limits = new(-2, 5);

    /// <summary>Only surrounding whitespace is removed from the quantity and unit.</summary>
    [Fact]
    public void Constructor_TrimsLabelsAndPreservesReadingAndLimits()
    {
        var reading = new Measurement("  Air flow\t", -1.25, " mL / s ", Limits);

        Assert.Equal("Air flow", reading.Type);
        Assert.Equal(-1.25, reading.Value);
        Assert.Equal("mL / s", reading.Unit);
        Assert.Same(Limits, reading.AllowedRange);
    }

    /// <summary>Restoration retains the original identity, finite reading and inclusive limits.</summary>
    [Fact]
    public void Restore_PreservesIdentityAndNormalizesLabels()
    {
        var original = new Measurement("Air flow", -1.25, "mL / s", Limits);
        var restored = Measurement.Restore(original.Id, " Air flow ", original.Value, " mL / s ", Limits);

        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.Type, restored.Type);
        Assert.Equal(original.Value, restored.Value);
        Assert.Equal(original.Unit, restored.Unit);
        Assert.Equal(original.AllowedRange, restored.AllowedRange);
    }

    /// <summary>Restoration requires a nonempty identity and all original reference values.</summary>
    [Fact]
    public void Restore_RejectsEmptyIdAndNullArguments()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>("id", () => Measurement.Restore(Guid.Empty, "Voltage", 1, "V", Limits));
        Assert.Throws<ArgumentNullException>("type", () => Measurement.Restore(id, null!, 1, "V", Limits));
        Assert.Throws<ArgumentNullException>("unit", () => Measurement.Restore(id, "Voltage", 1, null!, Limits));
        Assert.Throws<ArgumentNullException>("allowedRange", () => Measurement.Restore(id, "Voltage", 1, "V", null!));
    }

    /// <summary>Repeated observations have distinct identities even when their data matches.</summary>
    [Fact]
    public void Constructor_GeneratesDistinctNonEmptyIds()
    {
        var first = new Measurement("Voltage", 3, "V", Limits);
        var second = new Measurement("Voltage", 3, "V", Limits);

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(Guid.Empty, second.Id);
        Assert.NotEqual(first.Id, second.Id);
    }

    /// <summary>Callers cannot replace any property after construction.</summary>
    [Fact]
    public void PublicProperties_HaveNoPublicSetters()
    {
        Assert.All(typeof(Measurement).GetProperties(), property =>
            Assert.Null(property.GetSetMethod()));
    }

    /// <summary>Each missing argument is identified by its constructor parameter name.</summary>
    [Fact]
    public void Constructor_RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>("type", () => new Measurement(null!, 1, "V", Limits));
        Assert.Throws<ArgumentNullException>("unit", () => new Measurement("Voltage", 1, null!, Limits));
        Assert.Throws<ArgumentNullException>("allowedRange", () => new Measurement("Voltage", 1, "V", null!));
    }

    /// <summary>Both labels must contain at least one non-whitespace character.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void CreationAndRestoration_RejectBlankLabels(string blank)
    {
        Assert.Throws<ArgumentException>("type", () => Measurement.Restore(Guid.NewGuid(), blank, 1, "V", Limits));
        Assert.Throws<ArgumentException>("unit", () => Measurement.Restore(Guid.NewGuid(), "Voltage", 1, blank, Limits));
        Assert.Throws<ArgumentException>("type", () => new Measurement(blank, 1, "V", Limits));
        Assert.Throws<ArgumentException>("unit", () => new Measurement("Voltage", 1, blank, Limits));
    }

    /// <summary>Non-finite readings cannot be recorded.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void CreationAndRestoration_RejectNonFiniteValues(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () =>
            Measurement.Restore(Guid.NewGuid(), "Voltage", value, "V", Limits));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new Measurement("Voltage", value, "V", Limits));
    }

    /// <summary>Both endpoints pass, and failed readings retain their original values.</summary>
    [Theory]
    [InlineData(double.MinValue, false)]
    [InlineData(-2.1, false)]
    [InlineData(-2, true)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(5.1, false)]
    [InlineData(double.MaxValue, false)]
    public void IsWithinRange_EvaluatesTheUnmodifiedReading(double value, bool expected)
    {
        var reading = new Measurement("Voltage", value, "V", Limits);

        Assert.Equal(value, reading.Value);
        Assert.Equal(expected, reading.IsWithinRange);
    }

    /// <summary>A single-value limit accepts only an exact match.</summary>
    [Fact]
    public void IsWithinRange_RespectsSingleValueLimits()
    {
        var exact = new MeasurementRange(3, 3);

        Assert.True(new Measurement("Voltage", 3, "V", exact).IsWithinRange);
        Assert.False(new Measurement("Voltage", double.BitIncrement(3), "V", exact).IsWithinRange);
    }
}
