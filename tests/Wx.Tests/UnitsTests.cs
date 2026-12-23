using Wx.Core;

namespace Wx.Tests;

public class UnitsTests
{
    // Expected values: ICAO standard atmosphere (Doc 7488) and the SI brochure's exact definitions.
    [Fact]
    public void StandardPressureIs1013Hectopascals() =>
        Assert.Equal(101325, 29.9213 * Units.PascalsPerInchHg, 1.0);

    [Fact]
    public void OneHundredKnotsIs51Point44MetresPerSecond() =>
        Assert.Equal(51.4444, 100 * Units.MpsPerKnot, 0.0001);

    [Fact]
    public void FlightLevel350Is10668Metres() =>
        Assert.Equal(10668, 35000 * Units.MetresPerFoot, 0.001);

    [Theory]
    [InlineData(270, 10, 10, 0)] // from the west blows east
    [InlineData(180, 10, 0, 10)] // from the south blows north
    [InlineData(45, 10, -7.0711, -7.0711)]
    public void WindComponentsPointWhereTheWindGoes(double fromDeg, double speedMps, double uMps, double vMps)
    {
        var wind = WindVector.FromDirection(Units.DegreesToRadians(fromDeg), speedMps);

        Assert.Equal(uMps, wind.UMps, 0.001);
        Assert.Equal(vMps, wind.VMps, 0.001);
        Assert.Equal(fromDeg, Units.RadiansToDegrees(wind.FromRad), 0.001);
        Assert.Equal(speedMps, wind.SpeedMps, 0.001);
    }
}
