using Wx.Core;

namespace Wx.Tests;

public class StationWeatherTests
{
    private const double Knot = Units.MpsPerKnot;
    private const double Foot = Units.MetresPerFoot;
    private const double ElevationM = 200;

    // West wind growing with height, and 2 C colder every 1,000 ft or so.
    private static readonly AtmosphereProfile Profile = new(
        [
            new AirLevel(100, West(20), 290, 280),
            new AirLevel(1500, West(40), 280, 270),
            new AirLevel(5500, West(60), 255, 240),
            new AirLevel(10700, West(100), 220, 200),
        ],
        West(10),
        101_000);

    [Fact]
    public void BlendsFromMetarToModel()
    {
        var weather = Build("18020KT 9999 CLR 20/10 A2992");

        Assert.DoesNotContain(weather.Derived, d => d.Contains("model", StringComparison.Ordinal));
        var winds = weather.Observation.TurbulentWinds;
        Assert.Equal([2000 * Foot, 3000 * Foot, 1300, 5300, 10500], winds.Select(w => w.AltitudeM), (a, b) => Math.Abs(a - b) < 1e-6);

        // Halfway at 2,000 ft: half of the south wind, half of the model's west wind.
        var model = Profile.At(ElevationM + (2000 * Foot)).Wind;
        Assert.Equal(model.UMps / 2, winds[0].Wind.UMps, 1e-9);
        Assert.Equal(10 * Knot, winds[0].Wind.VMps, 1e-9);
        Assert.Equal(Profile.At(ElevationM + (3000 * Foot)).Wind.UMps, winds[1].Wind.UMps, 1e-9);
        Assert.Equal(100 * Knot, winds[^1].Wind.UMps, 1e-9);

        var temperatures = weather.Observation.Temperatures;
        Assert.Null(temperatures[0].AltitudeM);
        Assert.Equal(293.15, temperatures[0].TemperatureK);
        Assert.Equal(220, temperatures[^1].TemperatureK);
        Assert.All(temperatures, t => Assert.True(t.DewPointK <= t.TemperatureK));
    }

    [Fact]
    public void FillsWhatTheMetarLeavesOutFromTheModel()
    {
        var silent = Build("///// 9999 CLR").Observation;
        Assert.Equal(West(10).UMps, silent.SurfaceWind!.Wind.UMps, 1e-9);
        Assert.Equal(101_000, silent.PressurePa);
        Assert.Equal(Profile.At(ElevationM).TemperatureK, silent.Temperatures[0].TemperatureK);

        var variable = Build("VRB03KT 9999 CLR 20/ A2992");
        Assert.Equal(3 * Knot, variable.Observation.SurfaceWind!.Wind.UMps, 1e-9);
        Assert.Equal(283.15, variable.Observation.Temperatures[0].DewPointK, 0.01);
        Assert.Contains("wind direction (reported variable, model used)", variable.Derived);
        Assert.Equal(0, Build("00000KT 9999 CLR 20/10 A2992").Observation.SurfaceWind!.Wind.SpeedMps);
    }

    /// <summary>The sim resets a station when it gets a bad string, so check every airport in the captured file.</summary>
    [Fact]
    public void EveryCapturedReportStillMakesAValidSimString()
    {
        // As many levels as we download, so the length is realistic.
        var levels = Enumerable.Range(0, 21).Select(i => new AirLevel(100 + (i * 800), WindVector.FromDirection(i * 0.3, i * 5), 300 - (i * 4), 295 - (i * 4.5))).ToArray();
        var profile = new AtmosphereProfile(levels, West(10), 101_000);
        foreach (var report in MetarTests.Captured().Reports)
        {
            var observation = StationWeather.Build(report, profile).Observation;
            var text = new ObservationEncoder().Encode(observation);
            var decoded = ObservationDecoder.Decode(text);
            Assert.True(decoded.Unrecognised.Count == 0, text);
            var differences = ObservationComparer.Compare(observation, decoded.Observation);
            Assert.True(differences.Count == 0, $"{string.Join("; ", differences)}: {text}");
            Assert.True(text.Length < ObservationEncoder.MaxLength, $"{text.Length}");
        }
    }

    private static ConvertedMetar Build(string groups) => StationWeather.Build(
        new SurfaceReport(MetarParser.Parse($"METAR XXXX 232000Z {groups}").Metar, GeoPoint.FromDegrees(30, -98), ElevationM, DateTimeOffset.UnixEpoch, ""), Profile);

    private static WindVector West(double knots) => new(knots * Knot, 0);
}
