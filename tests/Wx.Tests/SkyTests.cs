using Wx.Core;

namespace Wx.Tests;

/// <summary>The one sky of volumetric clouds: what it is made of, and how it changes.</summary>
public class SkyTests
{
    private static readonly DateTimeOffset TakeOff = new(2026, 12, 24, 17, 40, 0, TimeSpan.Zero);
    private static readonly ModelAtmosphere Model = new(GribTests.State(GribTests.Sample009), GribTests.State(GribTests.Sample009));

    /// <summary>
    /// Real reports of 2026-12-24 around Honolulu. On this flight the first version emptied the whole sky at once when
    /// Kalaeloa (PHJR) became the nearest airport, though the others still had clouds.
    /// </summary>
    private static readonly SurfaceReport[] Oahu =
    [
        Report("METAR PHNL 241653Z 06008KT 10SM FEW025 SCT043 23/17 A3010 RMK AO2 SLP192 T02280172 $", 21.3150, -157.9240, 2, 53),
        Report("METAR PHJR 241653Z 00000KT 10SM CLR 19/16 A3011 RMK AO2 SLP200 T01940161", 21.3120, -158.0700, 9, 53),
        Report("SPECI PHHI 241725Z AUTO 25004KT 10SM BKN023 BKN033 19/16 A3013 RMK AO2 RAE1655RAB12E25 CIG 020V027 SLP195 $", 21.4780, -158.0440, 255, 85),
        Report("METAR PHNG 241657Z AUTO 07008KT 10SM OVC049 23/17 A3008 RMK AO2 RAB16E30 SLP180 T02330167 PNO", 21.4500, -157.7630, 7, 57),
    ];

    private static readonly GeoPoint Honolulu = Oahu[0].Position;
    private static readonly GeoPoint Kalaeloa = Oahu[1].Position;

    [Fact]
    public void ClimbingPastAClearAirportKeepsTheCloudsAround()
    {
        var sky = new SingleField(new EngineOptions());
        var skies = new List<(double Second, IReadOnlyList<CloudLayer> Clouds)>();
        skies.Add((0, Clouds(sky, Honolulu, 3, 0, starting: true)));

        // Read from P3D: at 17:46:45Z, 17:47:43Z and 17:48:07Z. Then straight on for five minutes.
        (double Second, double LatitudeDeg, double LongitudeDeg, double HeightFt)[] track =
            [(405, 21.19, -157.96, 9658), (463, 21.2175, -158.0619, 10_939), (487, 21.224, -158.103, 11_661), (787, 21.305, -158.617, 20_000)];
        foreach (var (a, b) in track.Zip(track.Skip(1)))
        {
            for (var s = a.Second; s < b.Second; s += 5)
            {
                var share = (s - a.Second) / (b.Second - a.Second);
                var place = GeoPoint.FromDegrees(double.Lerp(a.LatitudeDeg, b.LatitudeDeg, share), double.Lerp(a.LongitudeDeg, b.LongitudeDeg, share));
                skies.Add((s, Clouds(sky, place, double.Lerp(a.HeightFt, b.HeightFt, share) * Units.MetresPerFoot, s)));
            }
        }

        Assert.Equal([2, 4], skies[0].Clouds.Select(c => c.Oktas));
        Assert.All(skies, s => Assert.True(s.Clouds.Sum(c => c.Oktas) >= 3, $"nearly clear after {s.Second} s"));
        var changes = skies.Zip(skies.Skip(1)).Where(p => !p.First.Clouds.SequenceEqual(p.Second.Clouds)).ToArray();
        Assert.All(changes, c => AssertSmall(c.First.Clouds, c.Second.Clouds));
        Assert.All(changes.Zip(changes.Skip(1)), p => Assert.True(p.Second.Second.Second - p.First.Second.Second >= 30));
    }

    [Fact]
    public void LowOverAnAirportItIsThatAirportsSky()
    {
        var sky = new SingleField(new EngineOptions());
        Assert.Equal(2, Clouds(sky, Honolulu, 100, 0, starting: true).Count);

        // Now stay low over Kalaeloa. It clears, but over minutes.
        var seconds = Enumerable.Range(1, 120).Select(i => i * 5).ToArray();
        var skies = seconds.Select(s => Clouds(sky, Kalaeloa, 300, s)).ToArray();
        Assert.NotEmpty(skies[10]);
        Assert.Empty(skies[^1]);

        var field = new WeatherField(Oahu, Model, TakeOff);
        Assert.Equal("PHJR", Assert.Single(field.SkySources(Kalaeloa, 300)).Report.Metar.StationId);
        Assert.Equal(4, field.SkySources(Kalaeloa, 3300).Count);
        Assert.Empty(field.SkySources(GeoPoint.FromDegrees(30, -150), 300));
    }

    [Fact]
    public void ASettledSkyIsLeftAlone()
    {
        var sky = new SingleField(new EngineOptions());
        var first = Clouds(sky, Along(0.5), 3000, 0, starting: true);
        for (var s = 5; s < 1200; s += 5)
        {
            // A holding pattern of a few miles is no reason to redraw anything.
            Assert.Same(first, Clouds(sky, Along(0.5 + (0.1 * Math.Sin(s / 60.0))), 3000, s));
        }
    }

    [Theory]
    [InlineData("8ST 1000 | ", 0.5, "4CU 1000")]
    [InlineData("8ST 1000 | ", 0.9, "7ST 1000")]
    [InlineData("4CU 1000 | 4CU 1200", 0.5, "4CU 1100")] // The same cloud.
    [InlineData("4CU 1000 | 4CU 3000", 0.5, "2CU 1000, 2CU 3000")] // Different ones.
    [InlineData("2CU 1000 | ", 0.1, "")]
    [InlineData("3CU 1000, 6ST 1200 | 6ST 1100", 0.5, "6ST 1120")] // Not added up. Base: (3 x 1000 + 6 x 1200 + 6 x 1100) / 15.
    [InlineData("8ST 1000 R | 8ST 1000", 0.6, "8ST 1000 R")]
    [InlineData("8ST 1000 R | 8ST 1000", 0.4, "8ST 1000")]
    [InlineData("2CU 1000 R, 8ST 2000 R | 8ST 2100", 0.8, "2CU 1000 R, 8ST 2020 R")] // Rain needs the lowest layer to have it.
    public void TheSkyIsAnAverage(string skies, double firstShare, string expected)
    {
        var parts = skies.Split('|');
        Assert.Equal(expected, Text(SkyBlend.Of([(Layers(parts[0]), firstShare), (Layers(parts[1]), 1 - firstShare)])));
    }

    [Theory]
    [InlineData("2CU 500, 6ST 1000, 8ST 2000", "2CU 500, 5CU 1000, 8ST 2000")]
    [InlineData("5ST 1000 R", "5CU 1000 R")]
    [InlineData("7ST 1000", "6CU 1000")] // Only from a blend: nearly overcast.
    [InlineData("6CI 9000", "6CI 9000")]
    public void BrokenCloudIsHeapsSoThatItHasGaps(string reported, string sent) =>
        Assert.Equal(sent, Text(VolumetricLayers.WithGaps(Layers(reported))));

    [Fact]
    public void OvercastOpensUpGradually()
    {
        // P3D draws ST solid at any cover, so it must turn into heaps while those are still nearly solid too.
        var (shown, target) = (Layers("8ST 1000") as IReadOnlyList<CloudLayer>, Layers("2CU 1000"));
        var texts = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            shown = SkySteps.Next(shown, target);
            texts.Add(Text(shown));
        }

        Assert.Equal(["7CU 1000", "6CU 1000", "5CU 1000", "4CU 1000", "3CU 1000", "2CU 1000"], texts);
    }

    /// <summary>At KPDC a faint layer reported 32 NM away took 12,000 ft off a solid deck in one step.</summary>
    [Fact]
    public void AFaintLayerDoesNotCutADeckShort()
    {
        CloudLayer[] shown = [new(CloudType.ST, 8, 1176, TopM: 6476)];
        CloudLayer[] target = [shown[0] with { TopM = 2787 }, new(CloudType.CU, 2, 2817, TopM: 6500)];
        IReadOnlyList<CloudLayer> sky = shown;
        var tops = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            sky = SkySteps.Next(sky, target);
            tops.Add(Math.Round(sky[0].TopM!.Value));
        }

        Assert.Equal([5476, 4476, 3476, 2787, 2787, 2787], tops);
        Assert.Equal(2, sky.Count);

        // And where the air is moist all the way up, the faint one is part of the deck. This air is so above 1,200 m.
        var moist = new AtmosphereProfile(Enumerable.Range(0, 20).Select(i => new AirLevel(i * 500, default(WindVector), 280 - (3 * i), 280 - (3 * i))).ToArray(), default, 101_325);
        var layers = CloudTops.Add([new(CloudType.ST, 8, 1200), new(CloudType.CU, 1, 2800), new(CloudType.ST, 8, 4000)], moist, 200);
        Assert.Equal([1200, 4000], layers.Select(l => l.BaseM));
        Assert.Equal(3970, layers[0].TopM);
    }

    [Fact]
    public void OneReportIsKeptAsItIs()
    {
        var layers = Layers("2CU 1000, 4CU 1100, 8ST 1200");
        Assert.Same(layers, SkyBlend.Of([(layers, 0.3), (Layers("8ST 100"), 0)]));
        Assert.Empty(SkyBlend.Of([]));
    }

    /// <summary>Whatever the two skies: every step is small and valid, and it gets there.</summary>
    [Fact]
    public void AnySkyBecomesAnyOtherInSmallSteps()
    {
        var random = new Random(1);
        for (var run = 0; run < 3000; run++)
        {
            var (shown, target) = (Random(), Random());
            var (start, steps) = (shown, 0);
            for (var next = SkySteps.Next(shown, target); !next.SequenceEqual(shown); next = SkySteps.Next(shown, target))
            {
                AssertSmall(shown, next);
                shown = next;
                Assert.True(++steps < 100, $"never settles: {Text(start)} to {Text(target)}, now {Text(shown)}");
            }

            Assert.False(SkySteps.IsNoticeable(shown, target), $"stuck: {Text(start)} to {Text(target)}, now {Text(shown)}");
            Assert.Equal(target.Select(c => (c.Type, c.Oktas, c.PrecipitationType)), shown.Select(c => (c.Type, c.Oktas, c.PrecipitationType)));
        }

        IReadOnlyList<CloudLayer> Random()
        {
            var layers = new List<CloudLayer>();
            var baseM = random.Next(30, 2000);
            var wet = random.Next(5) - 1;
            for (var i = random.Next(5); i > 0; i--)
            {
                var type = random.GetItems([CloudType.CU, CloudType.ST, CloudType.CI, CloudType.CB], 1)[0];
                var topM = baseM + random.Next(100, 4000);
                layers.Add(new CloudLayer(type, random.Next(1, 9), baseM, TopM: topM, PrecipitationType: layers.Count <= wet ? PrecipitationType.Rain : PrecipitationType.None));
                baseM = topM + random.Next(30, 2000);
            }

            return layers;
        }
    }

    private static void AssertSmall(IReadOnlyList<CloudLayer> from, IReadOnlyList<CloudLayer> to)
    {
        var what = $"{Text(from)} to {Text(to)}";
        Assert.True(to.Count <= VolumetricLayers.MostPlaces, what);
        Assert.All(to, c => Assert.True(c.Oktas is >= 1 and <= 8 && c.TopM > c.BaseM, what));
        Assert.All(to.Zip(to.Skip(1)), p => Assert.True(p.First.TopM < p.Second.BaseM, what));

        // Each layer has one before it that is much the same, or is one okta, new or about to go.
        Assert.All(to, c => Assert.True(c.Oktas == 1 || from.Any(f => IsNext(f, c)), what));
        Assert.All(from, c => Assert.True(c.Oktas == 1 || to.Any(t => IsNext(c, t)), what));

        // No top drops far: a step, and what a new layer may cut off. Unless the layer is about to go, and one above may come down by a twentieth of its height.
        var drop = 1000 + 630 + (from.Concat(to).Select(c => c.BaseM).DefaultIfEmpty().Max() * 0.05);
        Assert.All(from, c => Assert.True(c.Oktas == 1 || to.Any(t => IsNext(c, t) && t.TopM >= c.TopM - drop), "top: " + what));

        static bool IsNext(CloudLayer a, CloudLayer b) => Math.Abs(a.Oktas - b.Oktas) <= 1 && Math.Abs(a.BaseM - b.BaseM) <= Math.Max(150, 0.05 * a.BaseM) + 0.001;
    }

    private static IReadOnlyList<CloudLayer> Clouds(SingleField sky, GeoPoint place, double heightM, double second, bool starting = false)
    {
        var time = TakeOff.AddSeconds(second);
        var plan = sky.Plan(new PlanRequest(new WeatherField(Oahu, Model, time), place, 0, heightM, 0, time, starting, false, _ => false));
        return Assert.Single(plan.Stations).Weather.Clouds;
    }

    /// <param name="share">0 is Honolulu, 1 Kalaeloa.</param>
    private static GeoPoint Along(double share) => GeoPoint.FromDegrees(
        Honolulu.LatitudeDeg + (share * (Kalaeloa.LatitudeDeg - Honolulu.LatitudeDeg)),
        Honolulu.LongitudeDeg + (share * (Kalaeloa.LongitudeDeg - Honolulu.LongitudeDeg)));

    private static SurfaceReport Report(string text, double latitudeDeg, double longitudeDeg, double elevationM, int minutesAfter16) =>
        new(MetarParser.Parse(text).Metar, GeoPoint.FromDegrees(latitudeDeg, longitudeDeg), elevationM, new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.Zero).AddMinutes(minutesAfter16), text);

    private static CloudLayer[] Layers(string text) =>
    [
        .. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => t.Split(' ')).Select(p => new CloudLayer(
            Enum.Parse<CloudType>(p[0][1..]), p[0][0] - '0', int.Parse(p[1]), PrecipitationType: p.Length > 2 ? PrecipitationType.Rain : PrecipitationType.None)),
    ];

    private static string Text(IEnumerable<CloudLayer> clouds) =>
        string.Join(", ", clouds.Select(c => $"{c.Oktas}{c.Type} {c.BaseM:F0}{(c.PrecipitationType == PrecipitationType.Rain ? " R" : "")}"));
}
