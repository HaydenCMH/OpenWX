using System.IO.Compression;
using System.Text;
using Wx.App;
using Wx.Cli;
using Wx.Core;
using Wx.Sources;

namespace Wx.Tests;

public class HazardTests
{
    private const double EarthM = 6_371_000;
    private static readonly GeoPoint Middle = GeoPoint.FromDegrees(40, -90);
    private static readonly DateTimeOffset Noon = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<Sigmet> Real = SigmetReader.Read(Unzip("sigmets.json.gz"));

    [Fact]
    public void ReadsTheRealFile()
    {
        // Counted in the file with a separate script: 83 for these hazards, of which 2 have no heights.
        Assert.Equal(81, Real.Count);
        Assert.Equal(52, Real.Count(s => s.Hazard == SigmetHazard.Turbulence));
        Assert.Equal(10, Real.Count(s => s.Hazard == SigmetHazard.MountainWave));

        // "OCNL SEV TURB BLW FL180 ... CONDS CONTG BYD 2028Z". 18,000 ft is 5486.4 m.
        var boston = Assert.Single(Real, s => s.Name == "KBOS XRAY 2");
        Assert.Equal(0, boston.BaseM);
        Assert.Equal(5486.4, boston.TopM, 1e-6);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 20, 28, 0, TimeSpan.Zero), boston.ToUtc);
        var time = boston.FromUtc.AddHours(1);
        Assert.True(boston.Covers(GeoPoint.FromDegrees(42.75, -73.8), time));
        Assert.False(boston.Covers(GeoPoint.FromDegrees(42.75, -73.8), boston.ToUtc));
        Assert.False(boston.Covers(GeoPoint.FromDegrees(42.9, -78.7), time));
    }

    [Fact]
    public void ReadsAnAreaOnBothSidesOfTheDateLine()
    {
        var magadan = Assert.Single(Real, s => s.Name == "UHMM M04");
        var time = magadan.FromUtc;
        Assert.Equal(2, magadan.Areas.Count);
        Assert.True(magadan.Covers(GeoPoint.FromDegrees(65, -175), time));
        Assert.True(magadan.Covers(GeoPoint.FromDegrees(65, 178), time));
        Assert.False(magadan.Covers(GeoPoint.FromDegrees(65, -160), time));
        Assert.False(magadan.Covers(GeoPoint.FromDegrees(65, 170), time));
        Assert.False(magadan.Covers(GeoPoint.FromDegrees(65, 0), time));
    }

    [Fact]
    public void LeavesOutWithdrawnWarningsAndRefusesOtherFiles()
    {
        const string Item = """[{"hazard":"TURB","firId":"KBOS","seriesId":"X 1","base":0,"top":18000,"validTimeFrom":1,"validTimeTo":2,"coords":[{"lat":0,"lon":0},{"lat":1,"lon":0},{"lat":0,"lon":1}],"rawSigmet":"KBOS SIGMET 2 TEXT"}]""";
        Assert.Single(SigmetReader.Read(Encoding.UTF8.GetBytes(Item)));
        Assert.Empty(SigmetReader.Read(Encoding.UTF8.GetBytes(Item.Replace("TEXT", "CNL SIGMET 1", StringComparison.Ordinal))));
        Assert.Throws<FormatException>(() => SigmetReader.Read("<html>sign in</html>"u8.ToArray()));
        Assert.Throws<FormatException>(() => SigmetReader.Read("""{"error":"no"}"""u8.ToArray()));
        Assert.Throws<FormatException>(() => SigmetReader.Read("""[{"hazard":"TURB"}]"""u8.ToArray()));
    }

    /// <summary>Ellrod and Knapp (1992) call an index of 4 to 8 light to moderate, and 8 to 12 moderate, in 1e-7 per second squared.</summary>
    [Theory]
    [InlineData(3, Turbulence.None)]
    [InlineData(5, Turbulence.Light)]
    [InlineData(7, Turbulence.Moderate)]
    [InlineData(10, Turbulence.Heavy)]
    [InlineData(100, Turbulence.Heavy)]
    public void FollowsTheEllrodIndex(double index, Turbulence expected)
    {
        // Air that stretches at 1e-5 a second to the east, in a wind that grows with height.
        const double StretchingPerS = 1e-5;
        var shearPerS = index * 1e-7 / StretchingPerS;
        var clearAir = Hazards.ClearAir(At, Middle, At(Middle), [3000, 9000]);

        Assert.Equal(0, clearAir[0]);
        Assert.Equal(expected, Hazards.ToTurbulence(clearAir[1]));

        AtmosphereProfile At(GeoPoint point)
        {
            var eastM = (point.LongitudeRad - Middle.LongitudeRad) * Math.Cos(Middle.LatitudeRad) * EarthM;
            return new AtmosphereProfile(
                [.. Enumerable.Range(0, 17).Select(km => new AirLevel(km * 1000, new WindVector(StretchingPerS * eastM, shearPerS * km * 1000), 230, 220))],
                default,
                101_325);
        }
    }

    [Theory]
    [InlineData(10, 0, 0, Turbulence.None)]
    [InlineData(21, 0, 0, Turbulence.Light)]
    [InlineData(26, 0, 0, Turbulence.Moderate)]
    [InlineData(34, 0, 0, Turbulence.Heavy)]
    [InlineData(28, 14, 0, Turbulence.Heavy)]
    [InlineData(60, 20, 0, Turbulence.Heavy)]
    [InlineData(60, 20, 2000, Turbulence.None)]
    public void StrongWindIsRoughNearTheGround(double windKt, double gustExcessKt, double heightM, Turbulence expected) =>
        Assert.Equal(expected, Hazards.ToTurbulence(Hazards.NearGround(windKt * Units.MpsPerKnot, gustExcessKt * Units.MpsPerKnot, heightM)));

    [Fact]
    public void AWarningMeansModerateAndIsWorseOnlyWhereTheEstimateAgrees()
    {
        Assert.Equal(2, Hazards.Warned(0));
        Assert.Equal(2, Hazards.Warned(1));
        Assert.Equal(3, Hazards.Warned(2));
    }

    /// <summary>One level above its name, as docs/sim-findings.md measured how weak P3D's are.</summary>
    [Theory]
    [InlineData(0, Turbulence.None)]
    [InlineData(0.6, Turbulence.Light)]
    [InlineData(1, Turbulence.Moderate)]
    [InlineData(2, Turbulence.Heavy)]
    [InlineData(3, Turbulence.Severe)]
    public void SendsTheLevelThatFeelsRight(double intensity, Turbulence expected) => Assert.Equal(expected, Hazards.ToTurbulence(intensity));

    [Fact]
    public void CloudsMakeTheAirAtTheirHeightsRough()
    {
        var calm = Column(0, 0).Levels;

        // 3,000 to 6,000 m touches the layers at 3,000, 4,000, 5,000 and 6,500 m, of which the last reaches down to 5,750.
        var tower = Hazards.WithClouds(calm, [new(CloudType.CU, 8, 3000, TopM: 6000)]);
        Assert.Equal([3000, 4000, 5000], tower.Where(l => l.Turbulence > 0).Select(l => l.AltitudeM));
        Assert.All(tower.Where(l => l.Turbulence > 0), l => Assert.Equal(2, l.Turbulence));

        // A thin cloud between two layers still counts, and few clouds count for less.
        var few = Hazards.WithClouds(calm, [new(CloudType.CU, 2, 7300, TopM: 7600)]);
        Assert.Equal(0.55, Assert.Single(few, l => l.Turbulence > 0).Turbulence, 1e-9);

        Assert.Same(calm, Hazards.WithClouds(calm, [new(CloudType.ST, 8, 1000, TopM: 3000), new(CloudType.CI, 8, 9000, TopM: 9500)]));
        Assert.All(Hazards.WithClouds(Column(0, 2.5).Levels, [new(CloudType.CU, 8, 3000, TopM: 6000)]), l => Assert.Equal(2.5, l.Turbulence));
    }

    /// <summary>The air is 0 C at 2,000 m and cools by 6.5 C a kilometre.</summary>
    [Theory]
    [InlineData(CloudType.ST, 500, 1500, 278, Icing.None)] // Warm all through.
    [InlineData(CloudType.ST, 2000, 2200, 278, Icing.Trace)] // 0 to -1.3 C.
    [InlineData(CloudType.ST, 2500, 3300, 278, Icing.Light)] // -3 to -8 C.
    [InlineData(CloudType.ST, 2000, 4500, 278, Icing.Moderate)] // Deep.
    [InlineData(CloudType.CU, 2500, 3500, 278, Icing.Light)]
    [InlineData(CloudType.CU, 1000, 5000, 278, Icing.Moderate)]
    [InlineData(CloudType.CB, 1000, 9000, 278, Icing.Moderate)]
    [InlineData(CloudType.ST, 6000, 7000, 278, Icing.None)] // -26 C and colder: all ice.
    [InlineData(CloudType.CI, 2500, 3300, 278, Icing.None)]
    public void IceFormsWhereDropsAreBelowFreezing(CloudType type, double baseM, double topM, double surfaceK, Icing expected)
    {
        CloudLayer[] clouds = [new(type, 8, baseM, TopM: topM)];
        Assert.Equal(expected, Hazards.InClouds(clouds, 0, Air, surfaceK, _ => false)[0].Icing);

        // Counted from a station 400 m up it is the same cloud.
        CloudLayer[] fromStation = [new(type, 8, baseM - 400, TopM: topM - 400)];
        Assert.Equal(expected, Hazards.InClouds(fromStation, 400, Air, surfaceK, _ => false)[0].Icing);
    }

    [Fact]
    public void FreezingRainAndWarningsMakeIcingWorse()
    {
        CloudLayer[] wet = [new(CloudType.ST, 8, 2500, PrecipitationType: PrecipitationType.Rain, TopM: 3300)];
        Assert.Equal(Icing.Light, Hazards.InClouds(wet, 0, Air, 275, _ => false)[0].Icing);
        Assert.Equal(Icing.Moderate, Hazards.InClouds(wet, 0, Air, 271, _ => false)[0].Icing);
        Assert.Equal(Icing.Severe, Hazards.InClouds(wet, 0, Air, 271, _ => true)[0].Icing);
        Assert.Equal(Icing.Moderate, Hazards.InClouds(wet, 0, Air, 275, _ => true)[0].Icing);

        // No warning puts ice in warm cloud.
        CloudLayer[] warm = [new(CloudType.ST, 8, 500, TopM: 1500)];
        Assert.Equal(Icing.None, Hazards.InClouds(warm, 0, Air, 278, _ => true)[0].Icing);
    }

    [Fact]
    public void ReachesTheWeatherString()
    {
        var column = Column(2, 1);
        var text = new ObservationEncoder().Encode(column.ToObservation("GLOB"));
        Assert.Contains("KT&D304HG", text, StringComparison.Ordinal);
        Assert.Contains("KT&A9000MG", text, StringComparison.Ordinal);
        Assert.DoesNotContain("&D", new ObservationEncoder().Encode(Column(0, 0).ToObservation("GLOB")), StringComparison.Ordinal);
    }

    [Fact]
    public void TurbulenceComesGradually()
    {
        var step = ColumnSmoother.Step(Column(0, 0), Column(2, 2), 10, new RateLimits());
        Assert.Equal(0.5, step.SurfaceTurbulence, 1e-9);
        Assert.All(step.Levels, l => Assert.Equal(0.5, l.Turbulence, 1e-9));
    }

    [Fact]
    public void KeepsTheIcingOfASkyForAWhile()
    {
        var steady = new SteadyHazards(TimeSpan.FromMinutes(5));
        CloudLayer[] sky = [new(CloudType.ST, 8, 1000)];
        CloudLayer[] other = [new(CloudType.ST, 7, 1000)];
        Assert.Equal(Icing.Light, Ask(sky, 0, Icing.Light));
        Assert.Equal(Icing.Light, Ask([.. sky], 4, Icing.Moderate));
        Assert.Equal(Icing.Moderate, Ask(sky, 5, Icing.Moderate));
        Assert.Equal(Icing.Trace, Ask(other, 6, Icing.Trace));

        Icing Ask(IReadOnlyList<CloudLayer> clouds, int minute, Icing now) =>
            steady.Of("GLOB", clouds, Noon.AddMinutes(minute), c => [.. c.Select(l => l with { Icing = now })])[0].Icing;
    }

    [Fact]
    public async Task TheWeatherLoadsWithoutSigmets()
    {
        var sources = new SourceOptions();
        var recording = new Recording(Path.Combine(AppContext.BaseDirectory, "fixtures", "replay", "short"), sources.GfsLevelsHpa);
        var folder = Directory.CreateTempSubdirectory("wx-hazards-");
        try
        {
            sources = sources with { CacheDirectory = folder.FullName, MinimumMetarCount = 50 };
            var with = await Load(new Uri("https://example.test/sigmets.cache.json.gz"));
            Assert.Equal(81, with.Sigmets.Count);
            Assert.Empty(with.Problems);

            var without = await Load(new Uri("https://example.test/gone.json.gz"));
            Assert.Empty(without.Sigmets);
            Assert.Contains("no SIGMETs", Assert.Single(without.Problems), StringComparison.Ordinal);
            Assert.Equal(with.Reports.Count, without.Reports.Count);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        async Task<WeatherData> Load(Uri sigmets)
        {
            // No random number below 0.05, so the server never fails by itself.
            var clock = new FixedClock(recording.Track[0].Time);
            using var http = new HttpClient(new RecordedServer(recording, clock, new NoFaults()));
            var retrying = new RetryingHttp(http, clock, new Random(1));
            var downloader = new CachedDownloader(retrying, folder.FullName, clock);
            var chosen = sources with { SigmetUrl = sigmets };
            return await new WeatherLoader(new MetarSource(downloader, chosen), new GfsSource(retrying, chosen, clock), new SigmetSource(downloader, chosen)).LoadAsync(CancellationToken.None);
        }
    }

    private static AtmosphereProfile Air { get; } = new(
        [.. Enumerable.Range(0, 13).Select(km => new AirLevel(km * 1000, default, Units.ZeroCelsiusK + (6.5 * (2 - km)), 250))], default, 101_325);

    private static WeatherColumn Column(double surface, double aloft) => new()
    {
        BaseM = 0,
        SurfaceWind = new WindVector(10, 0),
        SurfaceTurbulence = surface,
        SurfaceTemperatureK = 288,
        SurfaceDewPointK = 280,
        PressurePa = 101_325,
        VisibilityM = 20_000,
        Levels = [.. WeatherColumn.LevelsM.Select(h => new AirLevel(h, new WindVector(10, 0), 260, 250, Turbulence: aloft))],
    };

    private static byte[] Unzip(string name)
    {
        using var output = new MemoryStream();
        using var gzip = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "replay", name)), CompressionMode.Decompress);
        gzip.CopyTo(output);
        return output.ToArray();
    }

    private sealed class NoFaults : Random
    {
        public override double NextDouble() => 0.99;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
