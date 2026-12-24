using Wx.App;
using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.Cli;

/// <summary>The commands that use today's weather and the engine: plan and run.</summary>
internal sealed class LiveCommands : IDisposable
{
    private readonly HttpClient http = RetryingHttp.CreateClient();
    private readonly WeatherLoader loader;
    private readonly StationSource stations;
    private readonly EngineOptions options;
    private readonly TextWriter output;

    public LiveCommands(SourceOptions sources, EngineOptions options, TextWriter output)
    {
        var retrying = new RetryingHttp(http, TimeProvider.System, Random.Shared);
        var downloader = new CachedDownloader(retrying, sources.CacheDirectory, TimeProvider.System);
        loader = new WeatherLoader(new MetarSource(downloader, sources), new GfsSource(retrying, sources, TimeProvider.System));
        stations = new StationSource(downloader, sources);
        (this.options, this.output) = (options, output);
    }

    public void Dispose() => http.Dispose();

    /// <summary>Prints every string that would be sent at the start of a flight here.</summary>
    public async Task PlanAsync(double latitudeDeg, double longitudeDeg, double altitudeM, double groundM)
    {
        var engine = await CreateEngineAsync();
        var data = await loader.LoadAsync(CancellationToken.None);
        engine.Update(data.Reports, data.Model);
        var now = DateTimeOffset.UtcNow;
        var point = GeoPoint.FromDegrees(latitudeDeg, longitudeDeg);
        var field = new WeatherField(data.Reports, data.Model, now);
        output.WriteLine($"{options.Depiction} at {latitudeDeg:F2}, {longitudeDeg:F2}, {altitudeM / Units.MetresPerFoot:F0} ft, {now:yyyy-MM-dd HH:mm}Z");
        if (options.Depiction == Depiction.SingleField)
        {
            var sources = field.SkySources(point, altitudeM - groundM);
            output.WriteLine($"clouds here: {(sources.Count > 0 ? "blended from the skies reported around" : "derived from GFS cloud cover, as no METAR within 54 NM reports the sky")}");
            foreach (var (report, share) in sources.Where(s => s.Share >= 0.01))
            {
                output.WriteLine($"  {share,4:P0} {report.RawText}");
            }
        }
        else
        {
            output.WriteLine($"clouds here: {(field.CloudSource(point) is { } report ? $"from {report.RawText}" : "derived from GFS cloud cover, as no METAR within 54 NM reports the sky")}");
        }

        output.WriteLine("derived everywhere: cloud types, their tops (from GFS humidity, or for storms from how high surface air would rise), and visibility beyond a METAR's maximum");
        output.WriteLine();

        // The engine spreads its calls over time, so step it until it has no more to say.
        var aircraft = new AircraftState(latitudeDeg, longitudeDeg, altitudeM, groundM, 0, 0, 288, 101_325);
        for (var second = 0; second < 60 && engine.Step(now.AddSeconds(second), aircraft) is { Count: > 0 } commands; second++)
        {
            foreach (var command in commands)
            {
                output.WriteLine(command is SimCommand.SetObservation c ? c.Text : command);
                if (command is SimCommand.SetObservation { Clouds: { Count: > 0 } clouds })
                {
                    output.WriteLine($"  layers for our add-on, with derived tops, and heaps lowered to where P3D draws them right: {string.Join(", ", clouds.Where(l => l.BaseM < VolumetricLayers.FillerBaseM).Select(l => $"{l.Oktas}{l.Type} {l.BaseM / Units.MetresPerFoot:F0}-{l.TopM / Units.MetresPerFoot:F0} ft"))}");
                }
            }
        }
    }

    /// <summary>Keeps the sim's weather live until cancelled, and prints a line a minute.</summary>
    public async Task RunAsync(Func<Task<ISimLink>> connect, CancellationToken cancellation)
    {
        var (engine, ticks) = (await CreateEngineAsync(), 0);
        await using var host = new WeatherHost(ConnectAsync, engine, loader.LoadAsync, TimeProvider.System, Log);
        output.WriteLine($"Showing live weather as {options.Depiction}. Press Ctrl+C to stop.");
        await host.RunAsync(
            () =>
            {
                if (host.Aircraft is { } aircraft && engine.Air is { } air && ticks++ % 60 == 10)
                {
                    var meant = air.At(aircraft.AltitudeM);
                    Log($"{aircraft.LatitudeDeg:F2}, {aircraft.LongitudeDeg:F2}, {aircraft.AltitudeM / Units.MetresPerFoot:F0} ft: " +
                        $"wind {Wind(WindVector.FromDirection(aircraft.AmbientWindFromRad, aircraft.AmbientWindMps))} (sent {Wind(meant.Wind)}), " +
                        $"{aircraft.AmbientTemperatureK - Units.ZeroCelsiusK:F0} C (sent {meant.TemperatureK - Units.ZeroCelsiusK:F0}), " +
                        $"{aircraft.SeaLevelPressurePa / Units.PascalsPerHectopascal:F1} hPa (sent {air.PressurePa / Units.PascalsPerHectopascal:F1})");
                }
            },
            cancellation);
        output.WriteLine("Stopped. The sim keeps the last weather.");

        // Tops are only estimated for the one sky of volumetric clouds.
        async Task<ISimLink> ConnectAsync() => options.Depiction == Depiction.SingleField
            ? new CloudTopLink(await connect(), new SharedMemoryAddOn(), TimeProvider.System)
            : await connect();
    }

    private void Log(string text) => output.WriteLine($"{DateTime.UtcNow:HH:mm:ss}Z {text}");

    private static string Wind(WindVector wind) => $"{Units.RadiansToDegrees(wind.FromRad):F0}/{wind.SpeedMps / Units.MpsPerKnot:F0}";

    private async Task<WeatherEngine> CreateEngineAsync() =>
        new(options, options.Depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, (await stations.GetAsync()).Value));
}
