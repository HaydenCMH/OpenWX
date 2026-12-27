using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.App;

/// <summary>The engine with its real sources, as wxctl and the tray app both use it.</summary>
public sealed class LiveWeather : IDisposable
{
    /// <summary>Taken by whoever sends live weather, because two at once would undo each other's.</summary>
    public const string LockName = @"Local\P3DLiveWeather.Live";

    private readonly HttpClient http = RetryingHttp.CreateClient();
    private readonly WeatherLoader loader;
    private readonly StationSource stations;
    private readonly EngineOptions options;

    public LiveWeather(SourceOptions sources, EngineOptions options)
    {
        var retrying = new RetryingHttp(http, TimeProvider.System, Random.Shared);
        var downloader = new CachedDownloader(retrying, sources.CacheDirectory, TimeProvider.System);
        loader = new WeatherLoader(new MetarSource(downloader, sources), new GfsSource(retrying, sources, TimeProvider.System), new SigmetSource(downloader, sources));
        stations = new StationSource(downloader, sources);
        this.options = options;
    }

    public void Dispose() => http.Dispose();

    public Task<WeatherData> LoadAsync(CancellationToken cancellation) => loader.LoadAsync(cancellation);

    public async Task<WeatherEngine> CreateEngineAsync() =>
        new(options, options.Depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, (await stations.GetAsync().ConfigureAwait(false)).Value)) { CloudsAreCut = CloudCut.Standard.IsApplied };

    /// <summary>Keeps the sim's weather live until cancelled.</summary>
    /// <param name="onTick">Called once a second.</param>
    /// <param name="syncTime">Whether to keep the sim's clock on real time, if that can change on the way. Otherwise the options say.</param>
    public async Task RunAsync(Func<Task<ISimLink>> connect, Action<string> log, Action<WeatherHost, WeatherEngine> onTick, CancellationToken cancellation, Func<bool>? syncTime = null)
    {
        var engine = await CreateEngineAsync().ConfigureAwait(false);
        await using var host = new WeatherHost(ConnectAsync, engine, loader.LoadAsync, TimeProvider.System, log, syncTime ?? (() => options.SyncTime));
        await host.RunAsync(() => onTick(host, engine), cancellation).ConfigureAwait(false);

        // Tops are only estimated for the one sky of volumetric clouds.
        async Task<ISimLink> ConnectAsync()
        {
            var link = await connect().ConfigureAwait(false);
            engine.CloudsAreCut = CloudCut.Standard.IsApplied; // P3D may have been started anew since.
            return options.Depiction == Depiction.SingleField ? new CloudTopLink(link, new SharedMemoryAddOn(), TimeProvider.System) : link;
        }
    }
}

/// <summary>Something only one program on this PC may hold at a time. Windows frees it if the program dies.</summary>
public sealed class OnlyOne : IDisposable
{
    private readonly Mutex mutex;

    private OnlyOne(Mutex mutex) => this.mutex = mutex;

    /// <returns>Null if someone else holds it.</returns>
    public static OnlyOne? TryTake(string name)
    {
        // Whoever creates it holds it. Owning it would tie it to a thread.
        var mutex = new Mutex(false, name, out var created);
        if (created)
        {
            return new OnlyOne(mutex);
        }

        mutex.Dispose();
        return null;
    }

    public void Dispose() => mutex.Dispose();
}
