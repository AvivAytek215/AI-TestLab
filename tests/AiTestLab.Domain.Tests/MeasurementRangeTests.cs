using AiTestLab.Domain.ValueObjects;

namespace AiTestLab.Domain.Tests;

/// <summary>Verifies range construction, membership, and value equality.</summary>
public class MeasurementRangeTests
{
    /// <summary>Finite ordered bounds are preserved exactly.</summary>
    [Theory]
    [InlineData(-3.5, -1.5)]
    [InlineData(2, 2)]
    [InlineData(double.MinValue, double.MaxValue)]
    public void Constructor_PreservesValidBounds(double min, double max)
    {
        var range = new MeasurementRange(min, max);

        Assert.Equal(min, range.Min);
        Assert.Equal(max, range.Max);
    }

    /// <summary>Reversed bounds are invalid.</summary>
    [Fact]
    public void Constructor_RejectsReversedBounds()
    {
        Assert.Throws<ArgumentException>(() => new MeasurementRange(2, 1));
    }

    /// <summary>Each bound must be finite regardless of ordering.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Constructor_RejectsNonFiniteBounds(double invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>("min", () => new MeasurementRange(invalid, 0));
        Assert.Throws<ArgumentOutOfRangeException>("max", () => new MeasurementRange(0, invalid));
    }

    /// <summary>Membership includes both endpoints and excludes non-finite readings.</summary>
    [Theory]
    [InlineData(-2, false)]
    [InlineData(-1, true)]
    [InlineData(0.5, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.NegativeInfinity, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void Contains_ChecksInclusiveBounds(double value, bool expected)
    {
        var range = new MeasurementRange(-1, 1);

        Assert.Equal(expected, range.Contains(value));
    }

    /// <summary>A single-value range excludes even its nearest representable neighbors.</summary>
    [Fact]
    public void Contains_EqualBoundsAcceptOnlyTheExactValue()
    {
        var range = new MeasurementRange(2, 2);

        Assert.True(range.Contains(2));
        Assert.False(range.Contains(double.BitDecrement(2)));
        Assert.False(range.Contains(double.BitIncrement(2)));
    }

    /// <summary>Both bounds participate in equality, and equal ranges have equal hashes.</summary>
    [Fact]
    public void Equality_DependsOnBothBounds()
    {
        var range = new MeasurementRange(1, 3);
        var sameBounds = new MeasurementRange(1, 3);

        Assert.Equal(range, sameBounds);
        Assert.Equal(range.GetHashCode(), sameBounds.GetHashCode());
        Assert.NotEqual(range, new MeasurementRange(0, 3));
        Assert.NotEqual(range, new MeasurementRange(1, 4));
    }
}
