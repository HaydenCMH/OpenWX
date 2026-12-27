using Wx.App;
using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>
/// Flies a track through <see cref="FakeSimLink"/>, second by second, with the weather data as it arrived that day.
/// Shows that our side is smooth. It cannot show that P3D is.
/// </summary>
/// <param name="prefix">Path and start of the file names, such as tests/fixtures/replay/short.</param>
internal sealed class ReplayCommand(string prefix, IReadOnlyList<int> levelsHpa)
{
    private static readonly TimeSpan MetarInterval = TimeSpan.FromMinutes(5);
    private const double LargestWindErrorMps = 5 * Units.MpsPerKnot;

    private readonly Recording recording = new(prefix, levelsHpa);

    /// <param name="Commands">Everything that was sent, in order.</param>
    public sealed record Result(bool Passed, IReadOnlyList<SimCommand> Commands, IReadOnlyList<string> Problems);

    public async Task<Result> RunAsync(EngineOptions options, TextWriter output, TimeSpan? limit = null, RateLimits? checkedAgainst = null, bool cloudsAreCut = false)
    {
        var (track, metars, sites) = (recording.Track, recording.Metars, recording.Sites);
        IDepictionStrategy strategy = options.Depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, sites);
        var engine = new WeatherEngine(options, strategy) { CloudsAreCut = cloudsAreCut };
        var start = track[0].Time;
        var end = limit is { } length && start + length < track[^1].Time ? start + length : track[^1].Time;
        await using var link = new FakeSimLink(recording.StateAt(start, 0), airspace: new SimAirspace(sites.Where(s => Recording.IsInSim(s.Id))));
        var check = new SmoothnessCheck(checkedAgainst ?? options.Limits);
        var problems = new List<string>();
        var errors = new List<double>();
        var latest = new Dictionary<string, SurfaceReport>();
        var (row, next, busiest, created, clouds, sky) = (0, 0, 0, 0, 0, "");
        ModelAtmosphere? model = null;
        var sigmets = SigmetReader.Read(recording.SigmetFile);

        for (var now = start; now <= end; now += TimeSpan.FromSeconds(1))
        {
            while (row < track.Count - 2 && track[row + 1].Time <= now)
            {
                row++;
            }

            var state = link.Fly(recording.StateAt(now, row));
            if (now > start + TimeSpan.FromSeconds(15))
            {
                check.Add(now, state);
            }

            var newest = recording.ModelAt(now);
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
                engine.Update([.. latest.Values], model, sigmets);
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
            var parked = link.Fly(recording.StateAt(end, track.Count - 2));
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

    private static bool IsExpected(SimException exception) =>
        exception is { Code: 14, Cause: SimCommand.SetObservation { Text: var text } } && !Recording.IsInSim(text[..text.IndexOf(' ', StringComparison.Ordinal)]);
}
