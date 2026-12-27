using System.IO.MemoryMappedFiles;
using System.Text;
using Wx.App;
using Wx.Cli;
using Wx.Core;
using Wx.Sim;

namespace Wx.Tests;

public class CloudTopTests
{
    private static readonly AircraftState Here = new(32.9, -97, 200, 200, 0, 0, 288, 101_325);

    /// <summary>
    /// Saturation vapour pressures of 23.4, 12.3 and 6.11 hPa at 20, 10 and 0 C, and moist lapse rates at 1000 hPa
    /// of 4.3, 6.5 and 8.6 K per km at 20, 0 and -20 C, are the rounded values of the usual meteorological tables.
    /// </summary>
    [Fact]
    public void TheFormulasGiveTheTablesValues()
    {
        Assert.Equal(12.27 / 23.37, Humidity.Relative(293.15, 283.15), 2);
        Assert.Equal(0.0149, Humidity.MixingRatio(293.15, 100_000), 3);
        foreach (var (celsius, lapse) in new[] { (20, 4.3), (0, 6.5), (-20, 8.6) })
        {
            var kelvin = celsius + 273.15;
            Assert.InRange(CloudTops.MoistLapseKPerM(kelvin, Humidity.MixingRatio(kelvin, 100_000)) * 1000, lapse - 0.2, lapse + 0.2);
        }
    }

    [Theory]
    [InlineData("8ST 1000", 2500, "1000-2500")] // Up to where the air turns dry.
    [InlineData("8ST 1000", 800, "1000-1300")] // The model has no cloud there, but the METAR does.
    [InlineData("8ST 1000 R", 1200, "1000-2500")] // Rain needs some depth.
    [InlineData("8ST 1000", 14000, "1000-10000")]
    [InlineData("2CU 1000", 14000, "1000-5000")]
    [InlineData("4CU 1000, 8ST 2000", 2500, "1000-1970, 2000-2500")] // They may not overlap.
    [InlineData("8ST 2000, 4CU 1000", 2500, "1000-1970, 2000-2500")]
    [InlineData("4CU 1000, 8ST 1050", 2500, "1000-2500")] // As good as one layer.
    [InlineData("4CU 1000, 8ST 6000", 1500, "1000-1600, 6000-6300")]
    public void LayersEndWhereTheAirTurnsDry(string clouds, double moistToM, string expected) =>
        Assert.Equal(expected, Show(CloudTops.Add(Layers(clouds), Air(moistToM, 6.5), 0)));

    [Fact]
    public void StormsReachWhereRisingAirStops()
    {
        // Warm, moist and unstable up to a tropopause at 12 km, as below a summer storm.
        var summer = Air(moistToM: 3000, lapseKPerKm: 7.5, surfaceC: 30, tropopauseM: 12_000);
        var storm = Assert.Single(CloudTops.Add(Layers("4CB 1000 R"), summer, 0));
        Assert.InRange(storm.TopM!.Value, 12_000, 16_500);

        // Cold and stable: nothing rises by itself, yet the METAR says there is a storm.
        var winter = Air(3000, 4, surfaceC: 0);
        Assert.Equal(0, CloudTops.StormTopM(winter, 0));
        Assert.Equal("1000-7000", Show(CloudTops.Add(Layers("4CB 1000 R"), winter, 0)));

        // It grows through the deck above it, without overlap.
        var through = CloudTops.Add(Layers("2CB 1000 R, 8ST 2000 R"), summer, 0);
        Assert.Equal([CloudType.CB, CloudType.ST, CloudType.CB], through.Select(c => c.Type));
        Assert.Equal(storm.TopM, through[2].TopM);
        Assert.All(through.Zip(through.Skip(1)), p => Assert.True(p.First.TopM < p.Second.BaseM));
        Assert.All(through, c => Assert.True(c.BaseM < c.TopM));
    }

    [Fact]
    public async Task WeatherGoesThroughTheAddOnWhileItAnswers()
    {
        var clock = new VirtualClock(DateTimeOffset.UnixEpoch);
        var sim = new FakeSimLink(Here);
        var addOn = new FakeCloudAddOn(sim) { Silent = true };
        await using var link = new CloudTopLink(sim, addOn, clock);
        var weather = new SimCommand.SetObservation(0, "GLOB 000000Z 09010KT 2CU040&CU000RNVN000N", Layers("2CU 1000"));

        Assert.NotEqual(0u, await link.SendAsync(weather));
        Assert.Empty(Said(1));
        Assert.Empty(Said(50)); // P3D may still be loading. At KRND the add-on answered 26 s after the first word from the sim.
        Assert.Equal([new CloudTopsChanged(false)], Said(30)); // Missing, which is said once.
        addOn.Silent = false;
        Assert.Equal([new CloudTopsChanged(true)], Said(5));
        Assert.Equal(0u, await link.SendAsync(weather));
        Assert.Equal(1, addOn.Count);

        // Without tops there is nothing for it to do.
        Assert.NotEqual(0u, await link.SendAsync(weather with { Clouds = [] }));

        // When it falls silent the weather still arrives, and it gets a minute's rest.
        addOn.Silent = true;
        Assert.NotEqual(0u, await link.SendAsync(weather));
        Assert.Equal([new CloudTopsChanged(false)], Said(30));
        addOn.Silent = false;
        Assert.Empty(Said(25));
        Assert.Equal([new CloudTopsChanged(true)], Said(20));
        Assert.Equal(1, addOn.Count);

        List<CloudTopsChanged> Said(int seconds)
        {
            var said = new List<CloudTopsChanged>();
            for (var i = 0; i < seconds; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                sim.Say(Here);
                while (link.Messages.TryRead(out var message))
                {
                    said.AddRange(message is CloudTopsChanged tops ? [tops] : []);
                }
            }

            return said;
        }
    }

    [Fact]
    public void TheSkyIsDrawnAgainWhenTheTopsBecomeOurs()
    {
        var options = new EngineOptions();
        var engine = new WeatherEngine(options, new SingleField(options));
        var world = GribTests.State(GribTests.Sample009);
        var text = "METAR KAAA 232100Z 00000KT 10SM BKN014 20/10 A2980";
        var now = new DateTimeOffset(2026, 12, 23, 21, 0, 0, TimeSpan.Zero);
        engine.Update([new SurfaceReport(MetarParser.Parse(text).Metar, GeoPoint.FromDegrees(32.9, -97), 200, now, text)], new ModelAtmosphere(world, world));
        Assert.All(Run(0, 10), c => Assert.All(c.Clouds, l => Assert.True(l.TopM > l.BaseM)));
        Assert.Empty(Run(10, 5));

        engine.Handle(new CloudTopsChanged(true));
        var again = Run(15, 5);
        Assert.Equal(2, again.Count);
        Assert.True(again[0].Clouds[0].BaseM > again[1].Clouds[0].BaseM);
        engine.Handle(new CloudTopsChanged(true));
        Assert.Empty(Run(20, 5));

        // A new sim starts without our add-on, whatever the last one had.
        engine.Handle(new SimOpened("P3D", new Version(5, 4)));
        engine.Handle(new CloudTopsChanged(true));
        Assert.Equal(2, Run(25, 5).Count);

        List<SimCommand.SetObservation> Run(int from, int seconds) =>
            [.. Enumerable.Range(from, seconds).SelectMany(s => engine.Step(now.AddSeconds(s), Here)).OfType<SimCommand.SetObservation>()];
    }

    /// <summary>What P3D needs to draw them all, as seen at KMIE: every layer moves, and no old place is left empty.</summary>
    [Fact]
    public void EveryLayerIsSentAndOldOnesAreOverwritten()
    {
        var options = new EngineOptions();
        var engine = new WeatherEngine(options, new SingleField(options));
        var world = GribTests.State(GribTests.Sample009);
        var now = new DateTimeOffset(2026, 12, 23, 21, 0, 0, TimeSpan.Zero);
        var sent = Fly("FEW015 SCT044 OVC055", 0, 10);
        var (near, real) = (sent[0], sent[1]);

        // Bases above sea level, the airport being at 200 m. The heaps at 657 and 1,541 m go down to 60 m above their step.
        Assert.Equal([657, 1310, 1876], real.Clouds.Take(3).Select(c => (int)Math.Round(c.BaseM)));
        Assert.Equal(VolumetricLayers.FewestPlaces, real.Clouds.Count);
        Assert.All(near.Clouds.Zip(real.Clouds), p => Assert.Equal(30.48, p.First.BaseM - p.Second.BaseM, 6));
        Assert.All(near.Clouds.Zip(real.Clouds), p => Assert.Equal(30.48, p.First.TopM!.Value - p.Second.TopM!.Value, 6));
        Assert.All(sent, c => Assert.All(c.Clouds.Zip(c.Clouds.Skip(1)), p => Assert.True(p.First.TopM < p.Second.BaseM)));

        // Without our add-on it is the ceiling only, as before.
        Assert.Contains("8ST062", real.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("CU0", real.Text, StringComparison.Ordinal);

        // A single layer later on takes as many places.
        var few = Fly("FEW015", 1200, 1200)[^1];
        Assert.Equal(VolumetricLayers.FewestPlaces, few.Clouds.Count);
        Assert.All(few.Clouds.Skip(1), c => Assert.True(c.BaseM >= VolumetricLayers.FillerBaseM));

        // More layers than places, after which the number never drops. Old layers may still be fading among the five.
        var many = Fly("FEW010 FEW020 SCT040 BKN060 OVC090", 2400, 1200)[^1].Clouds;
        Assert.Equal(5, many.Count(c => c.BaseM < VolumetricLayers.FillerBaseM));
        Assert.InRange(many.Count, 5, VolumetricLayers.MostPlaces);
        Assert.Equal(many.Count, Fly("FEW015", 3600, 1200)[^1].Clouds.Count);

        List<SimCommand.SetObservation> Fly(string clouds, int from, int seconds)
        {
            var text = $"METAR KAAA 232100Z 00000KT 10SM {clouds} 20/10 A2980";
            engine.Update([new SurfaceReport(MetarParser.Parse(text).Metar, GeoPoint.FromDegrees(32.9, -97), 200, now, text)], new ModelAtmosphere(world, world));
            return [.. Enumerable.Range(from, seconds).SelectMany(s => engine.Step(now.AddSeconds(s), Here)).OfType<SimCommand.SetObservation>()];
        }
    }

    /// <summary>KPDC: 3,859 to 21,248 ft was blue as one deck, and grey as decks at 3,859, 9,250 and 14,648 ft.</summary>
    [Theory]
    [InlineData(CloudType.ST, "1176-6476", "8:1176-2670 2:2820-3430 3:4464-5074")]
    [InlineData(CloudType.ST, "1176-4834", "8:1176-2670 3:2822-3432")] // 12,000 ft deep.
    [InlineData(CloudType.ST, "1176-3919", "8:1176-3919")] // 9,000 ft: one deck is grey enough.
    [InlineData(CloudType.ST, "500-9500", "8:500-1994 2:2829-3439 2:5159-5768 3:7488-8098")] // The deepest there is. Not seen in P3D.
    [InlineData(CloudType.CB, "1176-9000", "8:1176-9000")]
    public void DeepOvercastLetsLightThrough(CloudType type, string reported, string sent)
    {
        var heights = reported.Split('-');
        var layers = VolumetricLayers.WithLight([new(type, 8, int.Parse(heights[0]), TopM: int.Parse(heights[1]))]);
        Assert.Equal(sent, string.Join(' ', layers.Select(l => $"{l.Oktas}:{l.BaseM:F0}-{l.TopM:F0}")));
        Assert.All(layers.Zip(layers.Skip(1)), p => Assert.True(p.First.TopM < p.Second.BaseM));
    }

    /// <summary>
    /// Base in metres, tops in feet above it. P3D's steps are 625 m, and pictures at Lihue showed a cut deck solid only with
    /// its base on a step. A layer close above leaves no room to move it, so then more depth has to reach the next step.
    /// </summary>
    [Theory]
    [InlineData(1000, 2500, 6000, 1250, 7000)]
    [InlineData(1000, 4500, 6000, 1250, 7000)]
    [InlineData(1000, 5000, 6000, 1250, 12_000)]
    [InlineData(1250, 2500, 6000, 1250, 7000)]
    [InlineData(1280, 2500, 6000, 1280, 7000)] // Just above a step, so still solid.
    [InlineData(1000, 1000, 1300, 1000, 7000)]
    [InlineData(700, 1500, 1300, 700, 10_025)]
    public void CutFlatCloudFillsAHeightStep(double baseM, int feet, double nextM, double sentM, double asked)
    {
        CloudLayer[] real = [new(CloudType.ST, 8, baseM, TopM: baseM + (feet * 0.3048)), new(CloudType.CU, 5, nextM, TopM: nextM + 1000)];
        var sent = VolumetricLayers.ForCut(real);
        Assert.Equal(sentM, sent[0].BaseM, 3);
        Assert.Equal(asked, (sent[0].TopM!.Value - sentM) / 0.3048, 0);
        Assert.Equal(real[1], sent[1]);
    }

    /// <summary>Pictures at Knoxville: decks exactly on their steps gave a blue sky below, and 200 ft higher a grey one.</summary>
    [Fact]
    public void CutDecksAboveTheFirstGoALittleHigher()
    {
        CloudLayer[] decks = [new(CloudType.CU, 4, 100, TopM: 900), new(CloudType.ST, 8, 1250, TopM: 2700), new(CloudType.ST, 5, 3750, TopM: 4500), new(CloudType.ST, 8, 5625, TopM: 6400)];
        Assert.Equal([100, 1250, 3811, 5686], VolumetricLayers.ForCut(decks).Select(l => Math.Round(l.BaseM)));
    }

    /// <summary>In feet above the base. Every deck above the first is on a height step, 2,051 ft each.</summary>
    [Theory]
    [InlineData(5000, "8:0-5000")]
    [InlineData(5200, "8:0-1952 8:2051-4551")]
    [InlineData(12000, "8:0-4003 5:4101-6601 8:10253-12753")]
    public void DeepCutOvercastIsStacked(int feet, string expected)
    {
        var layers = VolumetricLayers.WithLight([new(CloudType.ST, 8, 0, TopM: feet * 0.3048)], areCut: true);
        Assert.Equal(expected, string.Join(' ', layers.Select(l => $"{l.Oktas}:{l.BaseM / 0.3048:F0}-{l.TopM / 0.3048:F0}")));
    }

    [Fact]
    public void TheEngineAsksForMoreOnlyIfP3DCuts()
    {
        var real = Depth(false);
        Assert.InRange(real, 100, 5000); // One deck either way, so the two can be compared.
        Assert.Equal(7000, Depth(true), 3);

        static double Depth(bool cut)
        {
            var options = new EngineOptions();
            var engine = new WeatherEngine(options, new SingleField(options)) { CloudsAreCut = cut };
            var world = GribTests.State(GribTests.Sample009);
            var text = "METAR KAAA 232100Z 00000KT 10SM OVC055 20/10 A2980";
            var now = new DateTimeOffset(2026, 12, 23, 21, 0, 0, TimeSpan.Zero);
            engine.Update([new SurfaceReport(MetarParser.Parse(text).Metar, GeoPoint.FromDegrees(32.9, -97), 200, now, text)], new ModelAtmosphere(world, world));
            var layer = Enumerable.Range(0, 10).SelectMany(s => engine.Step(now.AddSeconds(s), Here)).OfType<SimCommand.SetObservation>().Last().Clouds[0];
            return (layer.TopM!.Value - layer.BaseM) / 0.3048;
        }
    }

    /// <summary>Pictures at Lihue: any base from 2,200 to 4,100 ft gave the same bottom, and 4,300 to 6,000 ft the next.</summary>
    [Theory]
    [InlineData(CloudType.CU, "1219-1829", "685-1295")] // 4,000 to 6,000 ft.
    [InlineData(CloudType.CU, "1311-1829", "1310-1828")] // 4,300 ft is the lowest that counts for its step already.
    [InlineData(CloudType.CU, "1255-1829", "1255-1829")] // Just above a step, so still drawn as below it.
    [InlineData(CloudType.CU, "300-2700", "60-1460")] // Deeper would be drawn much taller at once.
    [InlineData(CloudType.CU, "1000-5000", "1000-5000")] // A real tower.
    [InlineData(CloudType.CU, "700-1300, 1400-2000", "685-1280, 1310-1910")]
    [InlineData(CloudType.CU, "700-900, 1000-1600", "685-885, 1000-1600")] // Both in one step.
    [InlineData(CloudType.ST, "1219-1829", "1219-1829")]
    [InlineData(CloudType.CB, "1219-9000", "1219-9000")]
    public void HeapsGoToTheBottomOfTheirHeightStep(CloudType type, string reported, string sent)
    {
        var layers = reported.Split(", ").Select(l => l.Split('-')).Select(l => new CloudLayer(type, 4, int.Parse(l[0]), TopM: int.Parse(l[1]))).ToArray();
        Assert.Equal(sent, Show(VolumetricLayers.WithLowTops(layers)));
    }

    [Theory]
    [InlineData("OVC055", null)] // The haze ends at the cloud by itself.
    [InlineData("BKN250", "&D5000")] // 3,000 m above the ground is 3,200 m, which is rounded up to 3,500, and P3D starts 1,500 m below the sea.
    [InlineData("CLR", null)]
    public void HazeDoesNotReachHighClouds(string clouds, string? depth)
    {
        var options = new EngineOptions();
        var world = GribTests.State(GribTests.Sample009);
        var now = new DateTimeOffset(2026, 12, 23, 21, 0, 0, TimeSpan.Zero);
        var text = $"METAR KAAA 232100Z 00000KT 10SM {clouds} 20/10 A2980";
        var engine = new WeatherEngine(options, new SingleField(options));
        engine.Update([new SurfaceReport(MetarParser.Parse(text).Metar, GeoPoint.FromDegrees(32.9, -97), 200, now, text)], new ModelAtmosphere(world, world));
        var last = Enumerable.Range(0, 10).SelectMany(s => engine.Step(now.AddSeconds(s), Here)).OfType<SimCommand.SetObservation>().Last().Text;
        var visibility = last.Split(' ').Single(w => w.Contains("KM", StringComparison.Ordinal) || w.Contains("NDV", StringComparison.Ordinal));
        Assert.Equal(depth ?? "", visibility.Contains('&') ? visibility[visibility.IndexOf('&')..] : "");
    }

    /// <summary>The offsets are those of native/WxClouds/CloudLink.h, counted by hand, and the numbers those of the SDK.</summary>
    [Fact]
    public async Task TheRequestIsLaidOutAsTheAddOnReadsIt()
    {
        var name = $@"Local\WxTest.{Guid.NewGuid():N}";
        using var addOn = new SharedMemoryAddOn(name);
        using var file = MemoryMappedFile.OpenExisting(name);
        using var view = file.CreateViewAccessor();
        var cloud = new CloudLayer(CloudType.CB, 5, 1000, CloudTop.Anvil, Turbulence.Heavy, PrecipitationRate.Moderate, PrecipitationType.Snow, 50, Icing.Light, 9000);
        var setting = addOn.SetAsync("GLOB 000000Z", [cloud with { Type = CloudType.CI }, cloud]);

        Assert.Equal(1, view.ReadInt32(4)); // Asked.
        Assert.Equal(1, view.ReadInt32(8)); // Set.
        Assert.Equal("GLOB\0\0\0\0", Text(12, 8));
        Assert.Equal(2, view.ReadInt32(20));
        Assert.Equal([4, 5, 2, 3, 2, 2, 2], Enumerable.Range(0, 7).Select(i => view.ReadInt32(24 + 44 + (4 * i))));
        Assert.Equal([1000f, 9000, 0, 50], Enumerable.Range(7, 4).Select(i => view.ReadSingle(24 + 44 + (4 * i))));
        Assert.Equal("GLOB 000000Z\0", Text(24 + (8 * 44), 13));

        // Refused by the sim.
        view.Write(24 + (8 * 44) + 2048, 3);
        view.Write(4, 3);
        Assert.False(await setting);

        // Nobody answers: the request is taken back, so that it cannot be served late.
        Assert.False(await addOn.SetAsync("GLOB 000000Z", [cloud]));
        Assert.Equal(0, view.ReadInt32(4));

        string Text(int at, int length)
        {
            var bytes = new byte[length];
            view.ReadArray(at, bytes, 0, length);
            return Encoding.ASCII.GetString(bytes);
        }
    }

    private static string Show(IReadOnlyList<CloudLayer> clouds) => string.Join(", ", clouds.Select(c => $"{c.BaseM:F0}-{c.TopM:F0}"));

    private static CloudLayer[] Layers(string text) =>
    [
        .. text.Split(", ").Select(t => t.Split(' ')).Select(w => new CloudLayer(
            Enum.Parse<CloudType>(w[0][1..]), w[0][0] - '0', double.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture),
            PrecipitationType: w.Length > 2 ? PrecipitationType.Rain : PrecipitationType.None)),
    ];

    /// <summary>Saturated up to one height and dry above, cooling steadily up to the tropopause.</summary>
    private static AtmosphereProfile Air(double moistToM, double lapseKPerKm, double surfaceC = 15, double tropopauseM = 11_000) => new(
        [
            .. Enumerable.Range(0, 171).Select(i => i * 100.0).Select(m =>
            {
                var kelvin = surfaceC + 273.15 - (lapseKPerKm * Math.Min(m, tropopauseM) / 1000);
                return new AirLevel(m, default, kelvin, Humidity.DewPointK(kelvin, m <= moistToM ? 1 : 0.2));
            }),
        ],
        default,
        101_325);
}
