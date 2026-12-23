using System.Diagnostics;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>
/// Gives a grid of stations contrasting skies, then changes them step by step. Frame gaps
/// measure stutter; the person at the sim judges what the sky looks like.
/// </summary>
internal sealed class CloudProbe(ProbeSession session, ProbeReport report, TimeSpan second)
{
    private const double SpacingNm = 30;
    private const string FewClouds = "2CU040&CU000RNVN000N";
    private const string Overcast = "8ST030&ST000FNVN000N";

    public async Task RunAsync()
    {
        var home = session.Aircraft;
        var stations = Grid(home.LatitudeDeg, home.LongitudeDeg);
        await session.SendAsync(new SimCommand.SubscribeFrames());
        await MeasureAsync("Baseline, no changes", "nothing should change", []);
        await session.SendAsync(new SimCommand.SetModeCustom());
        await session.SendAsync(new SimCommand.SetDynamicUpdateRate(0));
        try
        {
            foreach (var (id, latitudeDeg, longitudeDeg) in stations)
            {
                await session.PostAsync(new SimCommand.CreateStation(id, "Wx probe", latitudeDeg, longitudeDeg, home.GroundAltitudeM));
            }

            await MeasureAsync("Few clouds at all 9 stations", "an even sky of scattered cumulus in every direction", All(FewClouds, "27010KT"));
            await MeasureAsync("Same strings sent again", "no redraw, flicker or pop", All(FewClouds, "27010KT"));
            await MeasureAsync("Only the wind changed", "no redraw, flicker or pop", All(FewClouds, "28014KT"));
            await MeasureAsync(
                "Overcast at the 3 western stations only",
                "overcast to the west, scattered cumulus overhead and to the east; note hard edges, missing clouds or one sky everywhere",
                [.. stations.Select((s, i) => Observation(s.Id, i % 3 == 0 ? Overcast : FewClouds, "28014KT"))]);
            await MeasureAsync("Overcast everywhere, clouds merged over 60 s", "whether the change is gradual or sudden", All(Overcast, "28014KT", 60));
            await MeasureAsync("Few clouds everywhere, no merge time", "whether the change is gradual or sudden", All(FewClouds, "28014KT"));
        }
        finally
        {
            foreach (var (id, _, _) in stations)
            {
                await session.PostAsync(new SimCommand.RemoveStation(id));
            }
        }

        IReadOnlyList<SimCommand> All(string clouds, string wind, uint mergeSeconds = 0) =>
            [.. stations.Select(s => Observation(s.Id, clouds, wind, mergeSeconds))];
    }

    private static SimCommand Observation(string id, string clouds, string wind, uint mergeSeconds = 0) =>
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
                longitudeDeg + (eastNm / 60 / Math.Cos(latitudeDeg * Math.PI / 180))));
        }

        return stations;
    }

    private async Task MeasureAsync(string name, string lookFor, IReadOnlyList<SimCommand> commands)
    {
        report.Heading(name);
        report.Line($"look for: {lookFor}");
        var start = Stopwatch.GetTimestamp();
        foreach (var command in commands)
        {
            await session.PostAsync(command);
        }

        await Task.Delay(second * 20);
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
