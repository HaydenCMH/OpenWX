using Wx.App;
using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.Cli;

/// <summary>The commands that use today's weather and the engine: plan and run.</summary>
internal sealed class LiveCommands : IDisposable
{
    private readonly HttpClient http = RetryingHttp.CreateClient();
    private readonly MetarSource metars;
    private readonly GfsSource gfs;
    private readonly StationSource stations;
    private readonly EngineOptions options;
    private readonly TextWriter output;

    public LiveCommands(SourceOptions sources, EngineOptions options, TextWriter output)
    {
        var retrying = new RetryingHttp(http, TimeProvider.System, Random.Shared);
        var downloader = new CachedDownloader(retrying, sources.CacheDirectory, TimeProvider.System);
        (metars, gfs, stations) = (new MetarSource(downloader, sources), new GfsSource(retrying, sources, TimeProvider.System), new StationSource(downloader, sources));
        (this.options, this.output) = (options, output);
    }

    public void Dispose() => http.Dispose();

    /// <summary>Prints every string that would be sent at the start of a flight here.</summary>
    public async Task PlanAsync(double latitudeDeg, double longitudeDeg, double altitudeM, double groundM)
    {
        var engine = await CreateEngineAsync();
        var data = await LoadAsync(CancellationToken.None);
        engine.Update(data.Reports, data.Model);
        var now = DateTimeOffset.UtcNow;
        var point = GeoPoint.FromDegrees(latitudeDeg, longitudeDeg);
        var field = new WeatherField(data.Reports, data.Model, now);
        output.WriteLine($"{options.Depiction} at {latitudeDeg:F2}, {longitudeDeg:F2}, {altitudeM / Units.MetresPerFoot:F0} ft, {now:yyyy-MM-dd HH:mm}Z");
        output.WriteLine($"clouds here: {(field.CloudSource(point) is { } report ? $"from {report.RawText}" : "derived from GFS cloud cover, as no METAR within 54 NM reports the sky")}");
        output.WriteLine("derived everywhere: cloud types and tops, and visibility beyond a METAR's maximum");
        output.WriteLine();

        // The engine spreads its calls over time, so step it until it has no more to say.
        var aircraft = new AircraftState(latitudeDeg, longitudeDeg, altitudeM, groundM, 0, 0, 288, 101_325);
        for (var second = 0; second < 60 && engine.Step(now.AddSeconds(second), aircraft) is { Count: > 0 } commands; second++)
        {
            foreach (var command in commands)
            {
                output.WriteLine(command is SimCommand.SetObservation c ? c.Text : command);
            }
        }
    }

    /// <summary>Keeps the sim's weather live until cancelled, and prints a line a minute.</summary>
    public async Task RunAsync(ISimLink link, CancellationToken cancellation)
    {
        var engine = await CreateEngineAsync();
        var host = new WeatherHost(link, engine, LoadAsync, TimeProvider.System, text => output.WriteLine($"{DateTime.UtcNow:HH:mm:ss}Z {text}"));
        var ticks = 0;
        output.WriteLine($"Showing live weather as {options.Depiction}. Press Ctrl+C to stop.");
        await host.RunAsync(
            () =>
            {
                if (host.Aircraft is { } aircraft && engine.Air is { } air && ticks++ % 60 == 10)
                {
                    var meant = air.At(aircraft.AltitudeM);
                    output.WriteLine(
                        $"{DateTime.UtcNow:HH:mm:ss}Z {aircraft.LatitudeDeg:F2}, {aircraft.LongitudeDeg:F2}, {aircraft.AltitudeM / Units.MetresPerFoot:F0} ft: " +
                        $"wind {Wind(WindVector.FromDirection(aircraft.AmbientWindFromRad, aircraft.AmbientWindMps))} (sent {Wind(meant.Wind)}), " +
                        $"{aircraft.AmbientTemperatureK - Units.ZeroCelsiusK:F0} C (sent {meant.TemperatureK - Units.ZeroCelsiusK:F0}), " +
                        $"{aircraft.SeaLevelPressurePa / Units.PascalsPerHectopascal:F1} hPa (sent {air.PressurePa / Units.PascalsPerHectopascal:F1})");
                }
            },
            cancellation);
    }

    private static string Wind(WindVector wind) => $"{Units.RadiansToDegrees(wind.FromRad):F0}/{wind.SpeedMps / Units.MpsPerKnot:F0}";

    private async Task<WeatherEngine> CreateEngineAsync() =>
        new(options, options.Depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, (await stations.GetAsync()).Value));

    private async Task<WeatherData> LoadAsync(CancellationToken cancellation)
    {
        var surface = await metars.GetAsync(cancellation);
        var model = await gfs.GetAsync(cancellation);
        string?[] problems = [surface.Error, model.Error];
        return new WeatherData(surface.Value.Reports, model.Model, [.. problems.OfType<string>().Select(p => $"using older data: {p}")]);
    }
}
