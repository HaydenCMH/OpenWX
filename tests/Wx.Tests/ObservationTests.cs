using Wx.Cli;
using Wx.Core;

namespace Wx.Tests;

public class ObservationTests
{
    // The sample from CLAUDE.md, in the form the sim reads back.
    private const string ReadBackSample =
        "KSEA&A131 000000Z 00000KT&D985NG 100KM&B-581&D3048 2CU053&CU000FNMN-19N 15/05 Q1013 @@@ 65 15 270 20 | 196 15 270 25 |";

    [Fact]
    public void DecodesReadBackSample()
    {
        var (observation, elevationM, unrecognised) = ObservationDecoder.Decode(ReadBackSample);

        Assert.Empty(unrecognised);
        Assert.Equal("KSEA", observation.StationId);
        Assert.Equal(131, elevationM);
        Assert.Equal(985, observation.SurfaceWind!.DepthM);
        Assert.Equal(new VisibilityLayer(100_000, -581, 3048), Assert.Single(observation.Visibility));
        var cloud = Assert.Single(observation.Clouds);
        Assert.Equal((CloudType.CU, 2, CloudTop.Flat, PrecipitationRate.Moderate), (cloud.Type, cloud.Oktas, cloud.Top, cloud.PrecipitationRate));
        Assert.Equal(1615.44, cloud.BaseM, 0.01); // 5300 ft
        Assert.Equal(288.15, Assert.Single(observation.Temperatures).TemperatureK, 0.001);
        Assert.Equal(101300, observation.PressurePa);
        Assert.Equal(2, observation.Aloft.Count);
        Assert.Equal(1981.2, observation.Aloft[0].TopAltitudeM, 0.01); // 6500 ft
        Assert.Equal(10.289, observation.Aloft[0].Wind.UMps, 0.001); // 20 kt from the west
    }

    [Fact]
    public void EncodesSectionsInOrder()
    {
        var observation = new SimObservation("KSEA")
        {
            SurfaceWind = new SurfaceWind(Wind(200, 12), 25 * Units.MpsPerKnot, 300, Turbulence.Light, WindShear.Moderate),
            Visibility = [new VisibilityLayer(800, 0, 100)],
            Conditions = ["FG"],
            Clouds = [new CloudLayer(CloudType.ST, 8, 304.8, CloudTop.Flat, Icing: Icing.Light)],
            Temperatures = [new TemperatureLayer(271.15, 268.15)],
            PressurePa = 101325,
            Aloft = [new AloftLayer(10668, 219.15, Wind(310, 110))],
        };

        Assert.Equal(
            "KSEA 000000Z 20012G25KT&D300LM 0800NDV&B0&D100 FG 8ST010&ST000FNVN000L -02/-05 A2992 @@@ 350 -54 310 110 |",
            new ObservationEncoder().Encode(observation));
        Assert.Contains(" M02/M05 ", new ObservationEncoder(NegativeStyle.LetterM).Encode(observation), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 10, "36010KT")] // north is 360, never the calm-looking 000
    [InlineData(359.7, 10, "36010KT")]
    [InlineData(90, 0.2, "00000KT")]
    [InlineData(90, 105, "090105KT")]
    public void EncodesWindEdgeCases(double fromDeg, double speedKt, string expected) =>
        Assert.Equal($"KSEA 000000Z {expected}", new ObservationEncoder().Encode(new SimObservation("KSEA") { SurfaceWind = new SurfaceWind(Wind(fromDeg, speedKt)) }));

    [Fact]
    public void RefusesWhatTheSimCannotTake()
    {
        var encoder = new ObservationEncoder();
        var layer = new AloftLayer(1000, 280, Wind(270, 10));

        Assert.Throws<ArgumentException>(() => encoder.Encode(new SimObservation("TOOLONG")));
        Assert.Throws<ArgumentException>(() => encoder.Encode(new SimObservation("KSEA") { Aloft = [.. Enumerable.Repeat(layer, 200)] }));
        Assert.Throws<ArgumentException>(() => encoder.Encode(new SimObservation("KSEA")
        {
            Aloft = [layer],
            TurbulentWinds = [new TurbulentWindLayer(1000, Wind(270, 10), Turbulence.None, WindShear.Gradual)],
        }));
    }

    [Theory]
    [InlineData("10SM", 16093.44)]
    [InlineData("1/2SM", 804.672)]
    [InlineData("1 1/2SM", 2414.016)]
    [InlineData("0800NDV", 800)]
    public void DecodesVisibilityForms(string text, double expectedM)
    {
        var decoded = ObservationDecoder.Decode($"KSEA 000000Z 27010KT {text} 15/05");

        Assert.Empty(decoded.Unrecognised);
        Assert.Equal(expectedM, Assert.Single(decoded.Observation.Visibility).VisibilityM, 0.001);
    }

    [Fact]
    public void ReportsWhatItCannotRead() =>
        Assert.Equal(["WHAT", "1 2 3"], ObservationDecoder.Decode("KSEA 000000Z WHAT 15/05 @@@ 1 2 3 |").Unrecognised);

    [Fact]
    public void EveryValidProbeStringRoundTrips()
    {
        foreach (var (name, text) in StringProbe.Cases().Where(c => !c.Name.StartsWith("Nonsense", StringComparison.Ordinal)))
        {
            var decoded = ObservationDecoder.Decode(text);
            var again = ObservationDecoder.Decode(new ObservationEncoder().Encode(decoded.Observation));

            Assert.True(decoded.Unrecognised.Count == 0, $"{name}: {string.Join(' ', decoded.Unrecognised)}");
            Assert.True(again.Unrecognised.Count == 0, name);
            Assert.Empty(ObservationComparer.Compare(decoded.Observation, again.Observation));
        }
    }

    [Fact]
    public void ComparerFindsRealDifferences()
    {
        var sent = ObservationDecoder.Decode("KSEA 000000Z 35010KT 50KM 2CU040 -05/-10 A2992 @@@ 100 -5 270 40 |").Observation;
        var read = ObservationDecoder.Decode("KSEA 000000Z 01010KT 50KM 2ST040 05/10 A2950").Observation;

        var differences = ObservationComparer.Compare(sent, read);

        Assert.Contains(differences, d => d.StartsWith("surface wind direction", StringComparison.Ordinal));
        Assert.Contains(differences, d => d.StartsWith("cloud 1", StringComparison.Ordinal));
        Assert.Contains(differences, d => d.StartsWith("temperature 1", StringComparison.Ordinal));
        Assert.Contains(differences, d => d.StartsWith("pressure", StringComparison.Ordinal));
        Assert.Contains("aloft layers: sent 1, read 0", differences);
    }

    [Theory]
    [InlineData("A2988", "Q1011", true)] // 1011.85 hPa, as P3D read it back
    [InlineData("A2987", "Q1011", true)] // 1011.51
    [InlineData("A2987", "Q1012", false)] // rounded up
    [InlineData("A2953", "Q0999", true)] // 1000.00
    [InlineData("A2988", "Q1010", false)]
    [InlineData("A2988", "A2989", false)]
    public void ComparerExpectsPressureWithTheDecimalsDropped(string sent, string read, bool matches) =>
        Assert.Equal(matches, ObservationComparer.Compare(ObservationDecoder.Decode($"KSAT 000000Z {sent}").Observation, ObservationDecoder.Decode($"KSAT 000000Z {read}").Observation).Count == 0);

    private static WindVector Wind(double fromDeg, double speedKt) =>
        WindVector.FromDirection(Units.DegreesToRadians(fromDeg), speedKt * Units.MpsPerKnot);
}
