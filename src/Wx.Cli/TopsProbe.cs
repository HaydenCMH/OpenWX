using System.Diagnostics;
using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>
/// Sets weather with cloud tops through our add-on inside P3D, and checks that the text's wind and pressure and our
/// tops both arrive, stay, and survive a wind that changes every second. Pictures are up to the person at the sim.
/// </summary>
internal sealed class TopsProbe(ProbeSession session, ProbeReport report, TimeSpan second)
{
    private const double Foot = Units.MetresPerFoot;
    private const double BaseM = 4000 * Foot;
    private const double TopM = 7000 * Foot;
    private const int WindChanges = 15;
    private readonly ObservationEncoder encoder = new();
    private bool passed = true;

    public async Task<bool> RunAsync()
    {
        using var addOn = new SharedMemoryAddOn();
        await session.PostAsync(new SimCommand.SubscribeFrames());
        await session.PostAsync(new SimCommand.SetModeGlobal());
        await session.SendAsync(new SimCommand.SetDynamicUpdateRate(0));

        report.Heading("The add-on");
        addOn.Ask();
        await Task.Delay(second * 3);
        Check("answers", addOn.HasAnswered);
        if (!addOn.HasAnswered)
        {
            report.Line("Is WxClouds.dll of this version in P3D's add-ons, and was P3D started after it was put there?");
            return false;
        }

        report.Heading("Weather with tops");
        Check("accepts a near copy", await addOn.SetAsync(Text(15, 100 * Foot), Clouds(100 * Foot)));
        await Task.Delay(second);
        Check("accepts the sky", await addOn.SetAsync(Text(15), Clouds()));
        ShowLayers(addOn, "at once");
        await Task.Delay(second * 2);
        addOn.Ask();
        await Task.Delay(second);
        Check("tops are still ours after 3 s", ShowLayers(addOn, "after 3 s"));
        var text = await session.ReadAsync(id => new SimCommand.RequestStation(id, SingleField.StationId));
        report.Line($"SimConnect reads: {text ?? "no answer"}");
        Check("wind of the text arrived", text?.Contains("20015KT", StringComparison.Ordinal) == true);
        Check("pressure at the aircraft", Math.Abs(session.Aircraft.SeaLevelPressurePa - (29.5 * Units.PascalsPerInchHg)) < 50);

        report.Heading("Several layers");
        CloudLayer[] sky =
        [
            new(CloudType.CU, 2, 2400 * Foot, TopM: 4400 * Foot), new(CloudType.CU, 4, 5300 * Foot, TopM: 6300 * Foot),
            new(CloudType.ST, 8, 6400 * Foot, TopM: 11_400 * Foot),
        ];
        var full = VolumetricLayers.Fill(sky, VolumetricLayers.MostPlaces, nearCopy: false);
        Check("accepts 3 layers and 5 fillers, with only the ceiling in the text", await addOn.SetAsync(Text(15, clouds: [sky[2]]), full));
        await Task.Delay(second * 2);
        addOn.Ask();
        await Task.Delay(second);
        report.Line($"P3D's clouds after 2 s: {string.Join(", ", addOn.Layers.Select(l => $"{l.Oktas} oktas {l.BaseM / Foot:F0}-{l.TopM / Foot:F0} ft"))}");
        Check("all are there", addOn.Layers.Count == full.Count && addOn.Layers.Zip(full).All(p => Math.Abs(p.First.BaseM - p.Second.BaseM) < 10 && Math.Abs(p.First.TopM - p.Second.TopM!.Value) < 10));

        report.Heading("Haze under high cloud");
        CloudLayer[] high = [new(CloudType.CI, 6, 30_000 * Foot, TopM: 32_000 * Foot)];
        foreach (double? depthM in new double?[] { null, 5000 })
        {
            Check($"accepts a depth of {depthM?.ToString("F0") ?? "nothing"}", await addOn.SetAsync(Text(15, clouds: high, hazeDepthM: depthM), VolumetricLayers.Fill(high, 8, nearCopy: false)));
            await Task.Delay(second);
            var haze = await session.ReadAsync(id => new SimCommand.RequestStation(id, SingleField.StationId));
            report.Line($"SimConnect reads: {haze ?? "no answer"}");
            if (depthM is not null)
            {
                Check("P3D keeps our depth", haze?.Contains("&D5000", StringComparison.Ordinal) == true);
            }
        }

        report.Heading("Wind changing every second");
        await MeasureAsync("four layers", VolumetricLayers.Fill(sky, VolumetricLayers.FewestPlaces, nearCopy: false), sky[2]);
        await MeasureAsync("one layer", Clouds(), Clouds()[0]);
        addOn.Ask();
        await Task.Delay(second);
        Check("tops are still ours", ShowLayers(addOn, "afterwards"));
        return passed;

        async Task MeasureAsync(string name, IReadOnlyList<CloudLayer> clouds, CloudLayer inText)
        {
            await addOn.SetAsync(Text(15, clouds: [inText]), [.. VolumetricLayers.NearCopy(clouds)]);
            await Task.Delay(second);
            await addOn.SetAsync(Text(15, clouds: [inText]), clouds);
            await Task.Delay(second * 2);
            var start = Stopwatch.GetTimestamp();
            var accepted = 0;
            for (var i = 1; i <= WindChanges; i++)
            {
                accepted += await addOn.SetAsync(Text(15 + (i % 10), clouds: [inText]), clouds) ? 1 : 0;
                await Task.Delay(second);
            }

            Check($"{name}: all {WindChanges} accepted", accepted == WindChanges);
            var frames = session.Frames.Where(f => f >= start).ToArray();
            var gapsMs = frames.Zip(frames.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).Order().ToArray();
            report.Line(gapsMs.Length == 0 ? "frames: none seen" : $"frame gap: median {gapsMs[gapsMs.Length / 2]:F1} ms, 99th percentile {gapsMs[(int)(gapsMs.Length * 0.99)]:F1} ms, longest {gapsMs[^1]:F1} ms, over {gapsMs.Length} frames");
        }
    }

    private static CloudLayer[] Clouds(double upM = 0) => [new CloudLayer(CloudType.CU, 2, BaseM + upM, TopM: TopM + upM)];

    private string Text(int windKt, double upM = 0, CloudLayer[]? clouds = null, double? hazeDepthM = null) => encoder.Encode(new SimObservation(SingleField.StationId)
    {
        SurfaceWind = new SurfaceWind(WindVector.FromDirection(Units.DegreesToRadians(200), windKt * Units.MpsPerKnot)),
        Visibility = [new VisibilityLayer(50_000, DepthM: hazeDepthM)],
        Clouds = clouds ?? Clouds(upM),
        Temperatures = [new TemperatureLayer(288, 278)],
        PressurePa = 29.5 * Units.PascalsPerInchHg,
    });

    private bool ShowLayers(SharedMemoryAddOn addOn, string when)
    {
        var layers = addOn.Layers;
        report.Line($"P3D's clouds {when}: {string.Join(", ", layers.Select(l => $"{l.Oktas} oktas {l.BaseM / Foot:F0}-{l.TopM / Foot:F0} ft"))}");
        return addOn.HasAnswered && layers.Count == 1 && Math.Abs(layers[0].BaseM - BaseM) < 10 && Math.Abs(layers[0].TopM - TopM) < 10;
    }

    private void Check(string what, bool good)
    {
        passed &= good;
        report.Line($"{(good ? "ok" : "FAILED")}: {what}");
    }
}
