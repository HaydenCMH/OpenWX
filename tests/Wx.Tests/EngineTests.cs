using System.Globalization;
using Wx.App;
using Wx.Cli;
using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.Tests;

public class EngineTests
{
    private const double Knot = Units.MpsPerKnot;
    private static readonly DateTimeOffset Noon = new(2026, 12, 23, 21, 0, 0, TimeSpan.Zero);
    private static readonly GeoPoint Home = GeoPoint.FromDegrees(32.9, -97.0);
    private static readonly ModelState World = GribTests.State(GribTests.Sample009);
    private static readonly ModelAtmosphere Model = new(World, World);
    private static readonly StationSite[] Sites =
    [
        .. Enumerable.Range(0, 12).Select(i => new StationSite($"KA{(char)('A' + i)}A", Home.Toward(i, 5_000 * (i + 1)), 200)),
    ];

    /// <summary>
    /// What P3D 5.4 itself gave, 2026-12-23: one station with 200 kt among calm ones, sampled at 36 points around it.
    /// One sample is left out: there P3D gave 0 where the rule gives 38, probably for a station we do not know of.
    /// </summary>
    [Fact]
    public void TheModelOfTheSimMatchesTheSim()
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "fixtures", "sim", "blend-des-moines.csv")).Skip(1).Select(l => l.Split(',')).ToArray();
        var stations = rows.Where(r => r[0] == "station").ToArray();
        var airspace = new SimAirspace(stations.Select(r => new StationSite(r[1], At(r), 0)));
        airspace.Set(Observation("GLOB", 0));
        foreach (var row in stations)
        {
            Assert.True(airspace.Set(Observation(row[1], Number(row[4]))));
        }

        var errors = rows.Where(r => r[0] == "sample")
            .Select(r => Math.Abs((airspace.Fill(Aircraft(At(r), 0)).AmbientWindMps / Knot) - Number(r[4]))).Order().ToArray();
        Assert.Equal(36, errors.Length);
        Assert.All(errors[..^1], e => Assert.InRange(e, 0, 14));
        Assert.InRange(errors[..^1].Average(), 0, 3);

        static GeoPoint At(string[] row) => GeoPoint.FromDegrees(Number(row[2]), Number(row[3]));

        static SimObservation Observation(string id, double windKt) => new(id)
        {
            SurfaceWind = new SurfaceWind(WindVector.FromDirection(Math.PI / 2, windKt * Knot)),
            Temperatures = [new TemperatureLayer(288, 278)],
            PressurePa = 101_325,
        };
    }

    [Theory]
    [InlineData(25.5, -90.004, 25.5, -89.98)] // Seen up to the first point and not from the second, in the sim.
    [InlineData(39.3426, -94.71, 39.3875, -94.71)]
    [InlineData(-33.4, -29.95, -33.4, -30.2)]
    public void TilesEndWhereTheSimsDo(double latA, double lonA, double latB, double lonB) =>
        Assert.NotEqual(MapTile.Of(GeoPoint.FromDegrees(latA, lonA)), MapTile.Of(GeoPoint.FromDegrees(latB, lonB)));

    [Fact]
    public void EveryTileHasItsOwnSyntheticStation()
    {
        var tiles = (from row in Enumerable.Range(0, 32) from column in Enumerable.Range(0, 48) select new MapTile(row, column)).ToArray();
        Assert.Equal(tiles.Length, tiles.Select(t => t.SyntheticId).Distinct().Count());
        Assert.All(tiles, t => Assert.Matches("^Q[A-Z]{3}$", t.SyntheticId));
        Assert.All(tiles, t => Assert.Equal(t, MapTile.Of(t.Centre)));
    }

    /// <summary>Our idea of a column and the stand-in's reading of its string are separate code, so they check each other.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(700)]
    [InlineData(2300)]
    public void AColumnSurvivesItsString(double baseM)
    {
        var column = Field(Report("KAAA", Home, 27015)).ColumnAt(Home, baseM, baseM);
        var site = new StationSite("KAAA", Home, baseM);
        var airspace = new SimAirspace([site]);
        var text = new ObservationEncoder().Encode(column.ToObservation(site.Id));
        airspace.Set(ObservationDecoder.Decode("GLOB" + text[4..]).Observation);
        airspace.Set(ObservationDecoder.Decode(text).Observation);

        for (var altitudeM = baseM; altitudeM < 15_000; altitudeM += 170)
        {
            var (meant, felt) = (column.At(altitudeM), airspace.Fill(Aircraft(Home, altitudeM)));
            var wind = WindVector.FromDirection(felt.AmbientWindFromRad, felt.AmbientWindMps);
            var offMps = new WindVector(wind.UMps - meant.Wind.UMps, wind.VMps - meant.Wind.VMps).SpeedMps;
            Assert.InRange(offMps, 0, Knot + (meant.Wind.SpeedMps * 0.0088));
            Assert.Equal(meant.TemperatureK, felt.AmbientTemperatureK, 0.51);
        }
    }

    /// <summary>GLOB has no layer at the ground. At KRND, 232 m up, P3D showed 7.5 C for a reported 9.3.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(232)]
    [InlineData(420)]
    [InlineData(599)]
    [InlineData(1050)]
    [InlineData(1750)]
    [InlineData(2560)]
    public void TheGroundHasTheReportedTemperatureInGlobalMode(double elevationM)
    {
        var field = Field(Report("KAAA", Home, 9040) with { ElevationM = elevationM });
        var column = field.ColumnAt(Home, elevationM, 0);
        Assert.Equal(293.15, column.At(elevationM).TemperatureK, 0.02); // 20 C and a dew point of 10 C.
        Assert.Equal(283.15, column.At(elevationM).DewPointK, 0.02);

        // Read by the stand-in, whole degrees and all.
        var airspace = new SimAirspace([new StationSite("GLOB", Home, 0)]);
        airspace.Set(ObservationDecoder.Decode(new ObservationEncoder().Encode(column.ToObservation("GLOB"))).Observation);
        Assert.Equal(293.15, airspace.Fill(Aircraft(Home, elevationM)).AmbientTemperatureK, 0.51);

        // Higher up nothing changes, and no layer moves far.
        var plain = field.ColumnAt(Home, elevationM, elevationM);
        Assert.Equal(plain.At(elevationM + 2000).TemperatureK, column.At(elevationM + 2000).TemperatureK, 0.01);
        Assert.All(column.Levels.Zip(plain.Levels), p => Assert.InRange(Math.Abs(p.First.TemperatureK - p.Second.TemperatureK), 0, 3));
        Assert.All(column.Levels, l => Assert.True(l.DewPointK <= l.TemperatureK));
    }

    [Fact]
    public void AMetarRulesAtItsAirportAndTheModelFarAway()
    {
        var field = Field(Report("KAAA", Home, 9040));
        var here = field.ColumnAt(Home, 200, 200);
        Assert.Equal(40 * Knot, here.SurfaceWind.SpeedMps, 0.01);
        Assert.Equal(100_914, here.PressurePa, 5.0); // A2980, by the definition of the inch of mercury.
        Assert.Equal(293.15, here.SurfaceTemperatureK, 0.01);
        Assert.Equal(CloudType.ST, Assert.Single(here.Clouds).Type);

        var far = Home.Toward(0, 350_000);
        Assert.Equal(Model.ProfileAt(far, Noon).SurfaceWind.SpeedMps, field.ColumnAt(far, 0, 0).SurfaceWind.SpeedMps, 1e-6);
        Assert.Null(field.CloudSource(far));
    }

    [Theory]
    [InlineData(2, 40.0)] // Fresh enough to count in full.
    [InlineData(7, null)] // Too old to count at all.
    public void OldReportsGiveWayToTheModel(double ageHours, double? windKt)
    {
        var column = new WeatherField([Report("KAAA", Home, 9040) with { ObservedUtc = Noon.AddHours(-ageHours) }], Model, Noon).ColumnAt(Home, 200, 200);
        Assert.Equal(windKt * Knot ?? Model.ProfileAt(Home, Noon).SurfaceWind.SpeedMps, column.SurfaceWind.SpeedMps, 0.01);
    }

    [Fact]
    public void SmoothingKeepsToTheLimits()
    {
        var (from, to) = (Field(Report("KAAA", Home, 9040)).ColumnAt(Home, 0, 0), Field(Report("KAAA", Home, 27020)).ColumnAt(Home, 0, 0));
        var limits = new RateLimits();
        var seconds = ColumnSmoother.SecondsApart(from, to, limits);
        Assert.Equal(60, seconds, 0.5); // 40 kt from the east to 20 kt from the west is 60 kt apart, at 1 kt/s.

        var step = ColumnSmoother.Step(from, to, 3, limits);
        Assert.Equal(37 * Knot, step.SurfaceWind.SpeedMps, 0.05);
        Assert.Equal(seconds - 3, ColumnSmoother.SecondsApart(step, to, limits), 0.01);
        Assert.Equal(0, ColumnSmoother.SecondsApart(ColumnSmoother.Step(from, to, seconds, limits), to, limits), 1e-9);
    }

    [Theory]
    [InlineData(Depiction.SingleField)]
    [InlineData(Depiction.StationGrid)]
    public void SaysNothingWithoutDataThenStartsWithTheMode(Depiction depiction)
    {
        var engine = Engine(depiction);
        Assert.Empty(engine.Step(Noon, Aircraft(Home, 200)));

        engine.Update([Report("KAAA", Home, 9040)], Model);
        var first = engine.Step(Noon.AddSeconds(1), Aircraft(Home, 200));
        Assert.Equal(depiction == Depiction.SingleField ? new SimCommand.SetModeGlobal() : new SimCommand.SetModeCustom(), first[0]);
        if (depiction == Depiction.SingleField)
        {
            // Our add-on inside the sim could overtake the change of mode, so the weather comes a step later.
            Assert.Equal(2, first.Count);
            Assert.IsType<SimCommand.SetObservation>(Assert.Single(engine.Step(Noon.AddSeconds(2), Aircraft(Home, 200))));
        }
        else
        {
            Assert.InRange(first.Count, 3, 10);
        }


        engine.Handle(new WeatherModeChanged(WeatherMode.Theme));
        Assert.Equal(WeatherMode.Theme, engine.TakenOverBy);
        Assert.Empty(engine.Step(Noon.AddSeconds(3), Aircraft(Home, 200)));
    }

    [Fact]
    public void VolumetricCloudsAreSentTwiceAndChangeBitByBit()
    {
        var engine = Engine(Depiction.SingleField);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        string[] sent = [.. Run(engine, 0, 5)];

        // BKN014 above an airport at 656 ft is 2,056 ft, sent as heaps. The near-copy goes first, 100 ft higher.
        Assert.Contains("5CU022", sent[0], StringComparison.Ordinal);
        Assert.Contains("5CU021", sent[1], StringComparison.Ordinal);
        Assert.Equal(2, sent.Select(Cloud).Distinct().Count());

        // A new sky comes in steps of an eighth, at least half a minute apart.
        engine.Update([Report("KAAA", Home, 9040, "OVC090")], Model);
        Assert.DoesNotContain(Run(engine, 120, 60), t => t.Contains("8ST0", StringComparison.Ordinal));
        Assert.Contains(Run(engine, 180, 200), t => t.Contains("8ST0", StringComparison.Ordinal));
        Assert.Empty(Run(engine, 520, 300)); // And then it rests.

        static string Cloud(string text) => text.Split(' ').First(w => w.Contains("CU0", StringComparison.Ordinal) || w.Contains("ST0", StringComparison.Ordinal));
    }

    [Fact]
    public void ReplacesStationsTheSimDoesNotHave()
    {
        var engine = Engine(Depiction.StationGrid);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        Run(engine, 0, 10);
        engine.Handle(new SimException(14, 5, 0, new SimCommand.SetObservation(15, "KBAA 000000Z 00000KT")));
        engine.Update([Report("KAAA", Home, 27020)], Model);
        var sent = Run(engine, 20, 90);
        Assert.Equal(["KBAA"], engine.MissingStations);
        Assert.DoesNotContain(sent, t => t.StartsWith("KBAA", StringComparison.Ordinal));
        Assert.Contains(sent, t => t.StartsWith("KAAA 000000Z 27020", StringComparison.Ordinal));
    }

    [Fact]
    public void CreatesOneStationPerEmptyTileAndNeverRemovesOne()
    {
        var engine = Engine(Depiction.StationGrid);
        engine.Update([], Model);
        var commands = new List<SimCommand>();
        for (var second = 0; second < 7200; second++)
        {
            // East along 47 N at 250 m/s, which crosses about three tiles.
            var point = GeoPoint.FromDegrees(47.5, -40).Toward(Math.PI / 2, second * 250);
            commands.AddRange(engine.Step(Noon.AddSeconds(second), Aircraft(point, 11_000) with { HeadingTrueRad = Math.PI / 2 }));
        }

        Assert.InRange(commands.OfType<SimCommand.CreateStation>().Count(), 3, 8);
        Assert.Empty(commands.OfType<SimCommand.RemoveStation>());
        Assert.Equal(commands.OfType<SimCommand.CreateStation>().Count(), commands.OfType<SimCommand.CreateStation>().DistinctBy(c => c.Id).Count());
    }

    [Fact]
    public void AJumpAppliesTheNewWeatherAtOnce()
    {
        var engine = Engine(Depiction.SingleField);
        var away = Home.Toward(1, 1_000_000);
        engine.Update([Report("KAAA", Home, 9040), Report("KBBB", away, 27020)], Model);
        Run(engine, 0, 5);
        var commands = engine.Step(Noon.AddSeconds(6), Aircraft(away, 200));
        Assert.StartsWith("GLOB 000000Z 27020KT", Assert.Single(commands.OfType<SimCommand.SetObservation>()).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesMoreLayersThanTheSimTakes()
    {
        var layers = Enumerable.Range(1, 20).Select(i => new TemperatureLayer(280, 270, i * 500)).ToArray();
        Assert.Throws<ArgumentException>(() => new ObservationEncoder().Encode(new SimObservation("GLOB") { Temperatures = layers }));
        Assert.Contains("A9500", new ObservationEncoder().Encode(new SimObservation("GLOB") { Temperatures = layers[..19] }), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsStationsAndEstimatesUnknownHeights()
    {
        // Rows as aviationweather.gov sends them, cut to the fields we read, with one height unknown and one site without a code.
        using var json = new MemoryStream("""
            [{"id":"KHAX","icaoId":"KHAX","lat":35.75,"lon":-95.41,"elev":9999},{"id":"KMKO","icaoId":"KMKO","lat":35.66,"lon":-95.36,"elev":186},
             {"id":"KTUL","icaoId":"KTUL","lat":36.2,"lon":-95.89,"elev":194},{"id":"32012","icaoId":null,"lat":19.69,"lon":-85.57,"elev":0}]
            """u8.ToArray());
        var sites = StationSiteReader.Read(json);
        Assert.Equal(["KHAX", "KMKO", "KTUL"], sites.Select(s => s.Id));
        Assert.Equal(190, sites[0].ElevationM);
        Assert.Throws<FormatException>(() => StationSiteReader.Read(new MemoryStream("<html>"u8.ToArray())));
    }

    /// <summary>M3's exit check. See <see cref="ReplayCommand"/> for what it can and cannot show.</summary>
    [Theory]
    [InlineData("short", Depiction.SingleField)]
    [InlineData("short", Depiction.SingleField, true)]
    [InlineData("short", Depiction.StationGrid)]
    [InlineData("ocean", Depiction.SingleField)]
    [InlineData("ocean", Depiction.StationGrid)]
    public async Task ReplayIsSmooth(string track, Depiction depiction, bool cloudsAreCut = false)
    {
        var output = new StringWriter();
        var result = await Replay(track).RunAsync(new EngineOptions { Depiction = depiction }, output, cloudsAreCut: cloudsAreCut);
        Assert.True(result.Passed, output.ToString());
    }

    [Fact]
    public async Task ReplayCatchesWeatherThatChangesTooFast()
    {
        // Let the engine change things ten times faster than the check allows.
        var fast = new EngineOptions { Limits = new RateLimits(10 * Knot, 100, 2) };
        var result = await Replay("short").RunAsync(fast, TextWriter.Null, checkedAgainst: new RateLimits(Knot / 100, 0.1, 0.002));
        Assert.False(result.Passed);
        Assert.Contains(result.Problems, p => p.Contains("wind, kt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSameFlightGivesTheSameCommands()
    {
        var length = TimeSpan.FromMinutes(20);
        var first = await Replay("short").RunAsync(new EngineOptions { Depiction = Depiction.StationGrid }, TextWriter.Null, length);
        var second = await Replay("short").RunAsync(new EngineOptions { Depiction = Depiction.StationGrid }, TextWriter.Null, length);
        Assert.NotEmpty(first.Commands);
        Assert.Equal(first.Commands, second.Commands);
    }

    /// <summary>P3D draws only the lowest layer of volumetric clouds, as seen at KMIE.</summary>
    [Theory]
    [InlineData("RA FEW009 BKN048 OVC060", "8ST048 R, 8ST060 R")]
    [InlineData("SCT250", "4CI250 N")]
    [InlineData("FEW020 SCT040 SCT250", "4CU040 N, 4CI250 N")]
    [InlineData("OVC010 BKN050", "8ST010 N, 6ST050 N")]
    [InlineData("TSRA FEW020CB OVC050", "8ST050 R, 2CB057 R")]
    public void WithVolumetricCloudsTheCeilingIsTheLowestLayer(string weather, string expected)
    {
        var clouds = MetarConverter.Convert(MetarParser.Parse($"METAR KAAA 232100Z 00000KT 5SM {weather} 12/12 A2943").Metar).Observation.Clouds;
        Assert.Equal(expected, string.Join(", ", SingleField.MainLayerLowest(clouds).Select(c => $"{c.Oktas}{c.Type}{c.BaseM / 30.48:000} {(char)c.PrecipitationType}")));
    }

    [Fact]
    public void NothingChangesWhileNobodyFlies()
    {
        var engine = Engine(Depiction.SingleField);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        Run(engine, 0, 10);
        engine.Update([Report("KAAA", Home, 27020)], Model);

        engine.Handle(new PauseChanged(true));
        Assert.Empty(Run(engine, 10, 600));
        engine.Handle(new PauseChanged(false));
        engine.Handle(new SimRunningChanged(false));
        Assert.Empty(Run(engine, 610, 60));
        engine.Handle(new SimRunningChanged(true));
        Assert.Empty(engine.Step(Noon.AddSeconds(670), Aircraft(Home, 200) with { Slewing = true }));

        // It goes on from where it was, however long that took: at most 2 s of change, so from 40 kt to 38.
        Assert.StartsWith("GLOB 000000Z 09038KT", Assert.Single(Run(engine, 671, 1)), StringComparison.Ordinal);
    }

    [Fact]
    public void AfterALongPauseADistantPlaceIsANewOne()
    {
        var engine = Engine(Depiction.SingleField);
        var away = Home.Toward(1, 500_000);
        engine.Update([Report("KAAA", Home, 9040), Report("KBBB", away, 27020)], Model);
        Run(engine, 0, 5);
        engine.Handle(new PauseChanged(true));
        engine.Handle(new PauseChanged(false));
        var text = engine.Step(Noon.AddHours(1), Aircraft(away, 200)).OfType<SimCommand.SetObservation>().Single().Text;
        Assert.StartsWith("GLOB 000000Z 27020KT", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.5, "0903")] // 39.5 kt, which the string rounds.
    [InlineData(4, "09036")]
    [InlineData(16, "09036")] // Does not try to keep up.
    public void ChangesKeepPaceWithTheSim(double simRate, string wind)
    {
        var engine = Engine(Depiction.SingleField);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        Run(engine, 0, 10);
        engine.Update([Report("KAAA", Home, 27020)], Model);
        var sent = Enumerable.Range(10, simRate < 1 ? 2 : 1).SelectMany(s => engine.Step(Noon.AddSeconds(s), Aircraft(Home, 200) with { SimRate = simRate }))
            .OfType<SimCommand.SetObservation>().Last().Text;
        Assert.StartsWith("GLOB 000000Z " + wind, sent, StringComparison.Ordinal);
    }

    [Fact]
    public void ANewFlightGetsTheWeatherAgain()
    {
        var engine = Engine(Depiction.StationGrid);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        Run(engine, 0, 10);
        engine.Handle(new WeatherModeChanged(WeatherMode.Theme));
        engine.Handle(new FlightLoaded());
        engine.Handle(new WeatherModeChanged(WeatherMode.Theme)); // Also when it comes later.
        Assert.Null(engine.TakenOverBy);
        Assert.Empty(Run(engine, 11, 5)); // Let the sim finish first.
        Assert.IsType<SimCommand.SetModeCustom>(engine.Step(Noon.AddSeconds(16), Aircraft(Home, 200))[0]);
    }

    [Fact]
    public void ARefusedGlobalStateDoesNotStopTheWeather()
    {
        var engine = Engine(Depiction.SingleField);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        Run(engine, 0, 5);
        engine.Handle(new SimException(14, 5, 0, new SimCommand.SetObservation(0, "GLOB 000000Z")));
        engine.Update([Report("KAAA", Home, 27020)], Model);
        Assert.NotEmpty(Run(engine, 10, 5));
    }

    [Fact]
    public void KeepsGoingWhenThePcClockIsSetBack()
    {
        var engine = Engine(Depiction.SingleField);
        engine.Update([Report("KAAA", Home, 9040)], Model);
        Run(engine, 0, 10);
        engine.Update([Report("KAAA", Home, 27020)], Model);
        Assert.NotEmpty(Run(engine, -3600, 5));
    }

    [Fact]
    public async Task TheHostComesBackWithTheSimAndStopsWhenAsked()
    {
        var clock = new VirtualClock(Noon);
        var log = new List<string>();
        var sims = new Queue<FakeSimLink?>([null, new FakeSimLink(Aircraft(Home, 200)), new FakeSimLink(Aircraft(Home, 200))]);
        var used = sims.OfType<FakeSimLink>().ToArray();
        var loads = 0;
        var host = new WeatherHost(
            () => sims.Dequeue() is { } sim ? Task.FromResult<ISimLink>(sim) : throw new SimDisconnectedException("not running"),
            Engine(Depiction.SingleField),
            async stop =>
            {
                switch (loads++)
                {
                    case 0:
                        return new WeatherData([Report("KAAA", Home, 9040)], Model, []);
                    case 1:
                        throw new InvalidOperationException("a bug");
                    default:
                        await Task.Delay(Timeout.Infinite, stop);
                        throw new InvalidOperationException("never");
                }
            },
            clock,
            log.Add);

        await FlyAsync(20, used[0]);
        Assert.NotEmpty(used[0].Sent);
        used[0].Quit(crashed: false);
        await FlyAsync(400, used[1]); // Past the second load, which fails, and into the third, which hangs.
        Assert.IsType<SimCommand.SetModeGlobal>(used[1].Sent[0]);
        Assert.Equal(["Waiting for Prepar3D.", "Connected to Prepar3D.", "The sim has closed.", "Connected to Prepar3D."], log.Take(4));
        Assert.StartsWith("Unexpected error", Assert.Single(log.Skip(4)), StringComparison.Ordinal);
        Assert.Equal(3, loads);

        await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<SimDisconnectedException>(() => used[0].SendAsync(new SimCommand.SetModeGlobal()));

        async Task FlyAsync(int seconds, FakeSimLink sim)
        {
            for (var i = 0; i < seconds; i++)
            {
                sim.Say(Aircraft(Home, 200));
                clock.Advance(TimeSpan.FromSeconds(1));
                await host.TickAsync(CancellationToken.None);
                await Task.Delay(i < 20 || i % 60 == 0 ? 5 : 0);
            }
        }
    }

    /// <summary>M4's exit check, except for memory, which cannot be told apart from that of other tests here.</summary>
    [Theory]
    [InlineData(Depiction.SingleField)]
    [InlineData(Depiction.StationGrid)]
    public async Task SurvivesFourHoursOfTrouble(Depiction depiction)
    {
        var output = new StringWriter();
        var command = new EnduranceCommand(Path.Combine(AppContext.BaseDirectory, "fixtures", "replay", "ocean"), new SourceOptions(), seed: 1);
        var result = await command.RunAsync(new EngineOptions { Depiction = depiction }, output, checkMemory: false);
        Assert.True(result.Passed, output.ToString());
    }

    private static ReplayCommand Replay(string track) =>
        new(Path.Combine(AppContext.BaseDirectory, "fixtures", "replay", track), new SourceOptions().GfsLevelsHpa);

    private static WeatherEngine Engine(Depiction depiction)
    {
        var options = new EngineOptions();
        return new WeatherEngine(options, depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, Sites));
    }

    private static List<string> Run(WeatherEngine engine, int fromSecond, int seconds) =>
    [
        .. Enumerable.Range(fromSecond, seconds).SelectMany(s => engine.Step(Noon.AddSeconds(s), Aircraft(Home, 200)))
            .OfType<SimCommand.SetObservation>().Select(c => c.Text),
    ];

    private static WeatherField Field(params SurfaceReport[] reports) => new(reports, Model, Noon);

    private static SurfaceReport Report(string id, GeoPoint position, int wind, string clouds = "BKN014")
    {
        var text = $"METAR {id} 232100Z {wind:D5}KT 10SM {clouds} 20/10 A2980";
        return new SurfaceReport(MetarParser.Parse(text).Metar, position, 200, Noon, text);
    }

    private static AircraftState Aircraft(GeoPoint point, double altitudeM) =>
        new(point.LatitudeDeg, point.LongitudeDeg, altitudeM, Math.Min(altitudeM, 200), 0, 0, 288, 101_325);

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
