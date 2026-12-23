using System.Diagnostics;
using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>
/// Gives a grid of stations contrasting skies, then changes them step by step. Read-back
/// proves the stations took the change, frame gaps measure stutter, and the person at the
/// sim judges what the sky looks like.
/// </summary>
internal sealed class CloudProbe(ProbeSession session, ProbeReport report, TimeSpan second)
{
    // Near and high enough to stand about 7 degrees above the horizon from the middle station.
    private const double SpacingNm = 10;
    private const string HighOvercast = "8ST080&ST000FNVN000N";
    private const string Clear = "CLR";
    private const string Overcast = "8ST030&ST000FNVN000N";
    private const int Centre = 4;
    private const int West = 3;

    public async Task RunAsync()
    {
        var home = session.Aircraft;
        var stations = Grid(home.LatitudeDeg, home.LongitudeDeg);
        var nearest = await session.ReadAsync(id => new SimCommand.RequestNearestStation(id, home.LatitudeDeg, home.LongitudeDeg));
        report.Line($"nearest station before the probe: {nearest ?? "no answer"}");
        ShowExceptions("subscribe to frames", await session.SendAsync(new SimCommand.SubscribeFrames()));
        await StepAsync("Baseline", "nothing should change", 5, []);
        ShowExceptions("set custom mode", await session.SendAsync(new SimCommand.SetModeCustom()));
        ShowExceptions("stop dynamic weather", await session.SendAsync(new SimCommand.SetDynamicUpdateRate(0)));
        try
        {
            var created = new List<uint>();
            foreach (var (id, latitudeDeg, longitudeDeg) in stations)
            {
                created.Add(await session.PostAsync(
                    new SimCommand.CreateStation(id, "Wx probe", latitudeDeg, longitudeDeg, home.GroundAltitudeM)));
            }

            // The first step gives any creation exceptions time to arrive.
            await StepAsync("Clear sky", "do all clouds go?", 8, All(Clear));
            ShowExceptions("create stations", session.ExceptionsFor(created));
            await StepAsync("Overcast, no merge time", "does solid cloud appear, at once or slowly?", 10, All(Overcast));
            await StepAsync("Same overcast sent again", "does anything flicker or redraw?", 6, All(Overcast));
            await StepAsync("Only the wind changed", "does anything flicker or redraw?", 6, All(Overcast, "28014KT"));
            await StepAsync("Clear sky, no merge time", "does it clear, at once or slowly?", 8, All(Clear));
            await StepAsync("Overcast, merged over 15 s", "is the change gradual?", 20, All(Overcast, mergeSeconds: 15));
            await StepAsync(
                "Overcast to the WEST only",
                "look west: cloud there, clear overhead?",
                12,
                [.. stations.Select((s, i) => Observation(s.Id, i % 3 == 0 ? HighOvercast : Clear))]);
        }
        finally
        {
            foreach (var (id, _, _) in stations)
            {
                await session.PostAsync(new SimCommand.RemoveStation(id));
            }

            await session.PostAsync(new SimCommand.ShowText(10, "Wx probe finished"));
        }

        IReadOnlyList<SimCommand> All(string clouds, string wind = "27010KT", uint mergeSeconds = 0) =>
            [.. stations.Select(s => Observation(s.Id, clouds, wind, mergeSeconds))];

        async Task StepAsync(string name, string question, int seconds, IReadOnlyList<SimCommand> commands)
        {
            report.Heading(name);
            report.Line($"look for: {question}");
            await session.PostAsync(new SimCommand.ShowText(seconds, $"Wx probe: {name} - {question}"));
            var start = Stopwatch.GetTimestamp();
            var packetIds = new List<uint>();
            foreach (var command in commands)
            {
                packetIds.Add(await session.PostAsync(command));
            }

            await Task.Delay(second * seconds);
            ReportFrames(start);
            if (commands.Count > 0)
            {
                ShowExceptions("result", session.ExceptionsFor(packetIds));
                await ShowReadBackAsync("overhead", id => new SimCommand.RequestStation(id, stations[Centre].Id));
                await ShowReadBackAsync("west", id => new SimCommand.RequestStation(id, stations[West].Id));
                await ShowReadBackAsync("interpolated here", id => new SimCommand.RequestInterpolated(id, home.LatitudeDeg, home.LongitudeDeg, home.AltitudeM));
            }
        }
    }

    private static SimCommand Observation(string id, string clouds, string wind = "27010KT", uint mergeSeconds = 0) =>
        new SimCommand.SetObservation(mergeSeconds, $"{id} 000000Z {wind} 50KM {clouds} 15/05 A2992");

    /// <summary>Three rows of three, west to east, with the aircraft in the middle.</summary>
    private static List<(string Id, double LatitudeDeg, double LongitudeDeg)> Grid(double latitudeDeg, double longitudeDeg)
    {
        var stations = new List<(string, double, double)>();
        for (var i = 0; i < 9; i++)
        {
            var northNm = ((i / 3) - 1) * SpacingNm;
            var eastNm = ((i % 3) - 1) * SpacingNm;
            stations.Add((
                $"QWX{(char)('A' + i)}",
                latitudeDeg + (northNm / 60),
                longitudeDeg + (eastNm / 60 / Math.Cos(Units.DegreesToRadians(latitudeDeg)))));
        }

        return stations;
    }

    private async Task ShowReadBackAsync(string label, Func<uint, SimCommand> request) =>
        report.Line($"{label}: {await session.ReadAsync(request) ?? "no answer"}");

    private void ShowExceptions(string action, IReadOnlyList<SimException> exceptions) =>
        report.Line($"{action}: {(exceptions.Count == 0 ? "no exceptions" : string.Join(", ", exceptions.Select(e => e.Name)))}");

    private void ReportFrames(long start)
    {
        var frames = session.Frames.Where(f => f >= start).ToArray();
        if (frames.Length < 2)
        {
            report.Line("frames: too few to measure");
            return;
        }

        var gapsMs = frames.Zip(frames.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).Order().ToArray();
        report.Line($"frame gap: median {gapsMs[gapsMs.Length / 2]:F0} ms, 99th percentile {gapsMs[(int)(gapsMs.Length * 0.99)]:F0} ms, longest {gapsMs[^1]:F0} ms, over {frames.Length} frames");
    }
}
