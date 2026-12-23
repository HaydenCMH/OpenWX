using System.Globalization;
using System.IO.Compression;
using Wx.App;
using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>
/// Flies a track through <see cref="FakeSimLink"/>, second by second, with the weather data as it arrived that day.
/// Shows that our side is smooth. It cannot show that P3D is.
/// </summary>
internal sealed class ReplayCommand
{
    // How long after its nominal time each GFS run was complete. The 06Z and 12Z runs of the fixtures' day took 3 h 34-36 min.
    private static readonly TimeSpan ModelDelay = TimeSpan.FromMinutes(216);
    private static readonly TimeSpan MetarInterval = TimeSpan.FromMinutes(5);
    private const double LargestWindErrorMps = 5 * Units.MpsPerKnot;

    private readonly List<(DateTimeOffset Time, GeoPoint Point, double AltitudeM, double GroundM)> track;
    private readonly List<(DateTimeOffset Received, SurfaceReport Report)> metars;
    private readonly List<ModelState> models;
    private readonly IReadOnlyList<StationSite> sites;

    /// <param name="prefix">Path and start of the file names, such as tests/fixtures/replay/short.</param>
    /// <exception cref="FileNotFoundException">There is no such recording.</exception>
    public ReplayCommand(string prefix, IReadOnlyList<int> levelsHpa)
    {
        track = [.. Rows($"{prefix}-track.csv").Select(r => (Time(r[0]), GeoPoint.FromDegrees(Number(r[1]), Number(r[2])), Number(r[3]), Number(r[4])))];
        sites = StationSiteReader.Complete(Rows($"{prefix}-sites.csv").Select(r => (r[0], GeoPoint.FromDegrees(Number(r[1]), Number(r[2])), (double?)Number(r[3]))));
        metars = ReadMetars($"{prefix}-metars.csv.gz");
        models =
        [
            .. Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(prefix))!, Path.GetFileName(prefix) + "-gfs-*.grib2").Order(StringComparer.Ordinal)
                .Select(f => new ModelState(GribDecoder.DecodeAll(File.ReadAllBytes(f)), levelsHpa)),
        ];
    }

    /// <param name="Commands">Everything that was sent, in order.</param>
    public sealed record Result(bool Passed, IReadOnlyList<SimCommand> Commands, IReadOnlyList<string> Problems);

    public async Task<Result> RunAsync(EngineOptions options, TextWriter output, TimeSpan? limit = null, RateLimits? checkedAgainst = null)
    {
        IDepictionStrategy strategy = options.Depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, sites);
        var engine = new WeatherEngine(options, strategy);
        var start = track[0].Time;
        var end = limit is { } length && start + length < track[^1].Time ? start + length : track[^1].Time;
        await using var link = new FakeSimLink(StateAt(start, 0), airspace: new SimAirspace(sites.Where(s => IsInSim(s.Id))));
        var check = new SmoothnessCheck(checkedAgainst ?? options.Limits);
        var problems = new List<string>();
        var errors = new List<double>();
        var latest = new Dictionary<string, SurfaceReport>();
        var (row, next, busiest, created, clouds, sky) = (0, 0, 0, 0, 0, "");
        ModelAtmosphere? model = null;

        for (var now = start; now <= end; now += TimeSpan.FromSeconds(1))
        {
            while (row < track.Count - 2 && track[row + 1].Time <= now)
            {
                row++;
            }

            var state = link.Fly(StateAt(now, row));
            if (now > start + TimeSpan.FromSeconds(15))
            {
                check.Add(now, state);
            }

            var newest = ModelAt(now);
            if (now == start || (now - start).Ticks % MetarInterval.Ticks == 0 || newest != model)
            {
                for (; next < metars.Count && metars[next].Received <= now; next++)
                {
                    var report = metars[next].Report;
                    if (!latest.TryGetValue(report.Metar.StationId, out var old) || old.ObservedUtc <= report.ObservedUtc)
                    {
                        latest[report.Metar.StationId] = report;
                    }
                }

                model = newest;
                engine.Update([.. latest.Values], model);
            }

            while (link.Messages.TryRead(out var message))
            {
                if (message is SimException exception && !IsExpected(exception))
                {
                    problems.Add($"{now:HH:mm:ss}Z the sim refused: {exception.Name} {exception.Cause}");
                }

                engine.Handle(message);
            }

            var commands = engine.Step(now, state);
            var weatherCalls = 0;
            foreach (var command in commands)
            {
                await link.SendAsync(command);
                weatherCalls++;
                created += command is SimCommand.CreateStation ? 1 : 0;
                if (command is SimCommand.SetObservation { Text: var text } && text.StartsWith("GLOB", StringComparison.Ordinal))
                {
                    var newSky = string.Join(' ', ObservationDecoder.Decode(text).Observation.Clouds);
                    clouds += newSky == sky ? 0 : 1;
                    sky = newSky;
                }
            }

            busiest = Math.Max(busiest, weatherCalls);
            if (commands.OfType<SimCommand.RemoveStation>().Any())
            {
                problems.Add($"{now:HH:mm:ss}Z removed a station in flight");
            }

            // Well above the ground the model is the truth we aim for.
            if (now > start + TimeSpan.FromSeconds(60) && state.AltitudeM - state.GroundAltitudeM > 1500)
            {
                var truth = model.ProfileAt(GeoPoint.FromDegrees(state.LatitudeDeg, state.LongitudeDeg), now).At(state.AltitudeM).Wind;
                var here = WindVector.FromDirection(state.AmbientWindFromRad, state.AmbientWindMps);
                errors.Add(new WindVector(here.UMps - truth.UMps, here.VMps - truth.VMps).SpeedMps);
            }
        }

        var arrival = "";
        if (end == track[^1].Time)
        {
            var here = track[^1].Point;
            var last = latest.Values.Where(r => r.Metar.Wind?.FromRad is not null && r.Metar.PressurePa is not null).MinBy(r => r.Position.DistanceM(here))!;
            var parked = link.Fly(StateAt(end, track.Count - 2));
            var (told, felt) = (WindVector.FromDirection(last.Metar.Wind!.FromRad!.Value, last.Metar.Wind.SpeedMps), WindVector.FromDirection(parked.AmbientWindFromRad, parked.AmbientWindMps));
            var windOffKt = new WindVector(felt.UMps - told.UMps, felt.VMps - told.VMps).SpeedMps / Units.MpsPerKnot;
            var pressureOffHpa = (parked.SeaLevelPressurePa - last.Metar.PressurePa!.Value) / Units.PascalsPerHectopascal;
            arrival = $"on arrival, {windOffKt:F1} kt and {pressureOffHpa:F1} hPa from {last.RawText}";
            if (windOffKt > 3 || Math.Abs(pressureOffHpa) > 1)
            {
                problems.Add(arrival);
            }
        }

        problems.AddRange(check.Breaches);
        if (busiest > options.CallsPerSecond)
        {
            problems.Add($"{busiest} weather calls in one second");
        }

        errors.Sort();
        var typical = errors.Count == 0 ? 0 : errors[(int)(errors.Count * 0.95)];
        if (typical > LargestWindErrorMps)
        {
            problems.Add($"wind aloft differs from the model by {typical / Units.MpsPerKnot:F1} kt or more for 5% of the flight");
        }

        output.WriteLine($"  {start:HH:mm}-{end:HH:mm}Z, {link.Sent.Count} calls sent, at most {busiest} in a second; {created} stations created; {(strategy.GlobalMode ? $"{clouds} cloud updates; " : "")}{errors.Count(e => e > LargestWindErrorMps)} s with wind aloft over 5 kt off");
        output.WriteLine($"  wind aloft against the model: 95% within {typical / Units.MpsPerKnot:F1} kt, worst {(errors.Count == 0 ? 0 : errors[^1]) / Units.MpsPerKnot:F1} kt");
        foreach (var (name, worst) in check.Worst)
        {
            output.WriteLine($"  fastest {name}: {worst.Change:F2} in {worst.Seconds} s at {worst.Time:HH:mm:ss}Z, {worst.Share:P0} of what is allowed");
        }

        output.WriteLine($"  {arrival}");
        foreach (var problem in problems.Take(12))
        {
            output.WriteLine($"  PROBLEM {problem}");
        }

        output.WriteLine(problems.Count == 0 ? "  passed" : $"  FAILED with {problems.Count} problems");
        return new Result(problems.Count == 0, link.Sent, problems);
    }

    /// <summary>P3D does not have every airport we know of. Around Des Moines it lacked most with a digit in their ID.</summary>
    private static bool IsInSim(string id) => !id.Any(char.IsAsciiDigit);

    private static bool IsExpected(SimException exception) =>
        exception is { Code: 14, Cause: SimCommand.SetObservation { Text: var text } } && !IsInSim(text[..text.IndexOf(' ', StringComparison.Ordinal)]);

    private AircraftState StateAt(DateTimeOffset now, int row)
    {
        var (a, b) = (track[row], track[Math.Min(row + 1, track.Count - 1)]);
        var weight = b.Time > a.Time ? Math.Clamp((now - a.Time) / (b.Time - a.Time), 0, 1) : 0;
        var distanceM = a.Point.DistanceM(b.Point);
        var bearing = Math.Atan2(
            Math.Sin(b.Point.LongitudeRad - a.Point.LongitudeRad) * Math.Cos(b.Point.LatitudeRad),
            (Math.Cos(a.Point.LatitudeRad) * Math.Sin(b.Point.LatitudeRad)) - (Math.Sin(a.Point.LatitudeRad) * Math.Cos(b.Point.LatitudeRad) * Math.Cos(b.Point.LongitudeRad - a.Point.LongitudeRad)));
        var point = distanceM > 1 ? a.Point.Toward(bearing, distanceM * weight) : a.Point;
        var (altitudeM, groundM) = (double.Lerp(a.AltitudeM, b.AltitudeM, weight), double.Lerp(a.GroundM, b.GroundM, weight));
        return new AircraftState(
            point.LatitudeDeg, point.LongitudeDeg, altitudeM, groundM, 0, 0, 288, 101_325, bearing, altitudeM - groundM < 5, distanceM / Math.Max(1, (b.Time - a.Time).TotalSeconds));
    }

    /// <summary>The newest run that was out by then and covers the time, as <see cref="Wx.Sources.GfsSource"/> would pick.</summary>
    private ModelAtmosphere ModelAt(DateTimeOffset now)
    {
        var pair = models.GroupBy(m => m.CycleUtc).Where(g => g.Key + ModelDelay <= now).OrderByDescending(g => g.Key)
            .Select(g => (Earlier: g.LastOrDefault(m => m.ValidUtc <= now), Later: g.FirstOrDefault(m => m.ValidUtc > now)))
            .First(p => p is { Earlier: not null, Later: not null });
        return new ModelAtmosphere(pair.Earlier!, pair.Later!);
    }

    private static List<(DateTimeOffset, SurfaceReport)> ReadMetars(string path)
    {
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        var header = reader.ReadLine()!;
        var found = new List<(DateTimeOffset, SurfaceReport)>();
        while (reader.ReadLine() is { } line)
        {
            // One at a time, to keep each report with the time it was received.
            foreach (var report in MetarCsvReader.Read(new StringReader($"{header}\n{line}")).Reports)
            {
                found.Add((Time(line[(line.LastIndexOf(',') + 1)..]), report));
            }
        }

        return found;
    }

    private static IEnumerable<string[]> Rows(string path) => File.ReadLines(path).Skip(1).Select(l => l.Split(','));

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
