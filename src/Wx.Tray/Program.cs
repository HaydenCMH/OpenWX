using System.Diagnostics;
using Wx.App;
using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.Tray;

internal static class Program
{
    private const string AppLockName = @"Local\OpenWX.App";
    private const string ShowName = @"Local\OpenWX.Show";

    // Read by the weather's thread every second, so that a change needs no new start.
    private static volatile bool syncTime;

    private static string ConfigPath => Path.Combine(SourceOptions.DefaultDirectory, "config.json");

    /// <summary>One file is both the app and its setup. Setup puts WxBridge.dll beside the app, so without that this is setup.</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is [WindowsEntries.UninstallArgument])
        {
            SetupDialog.Uninstall(Installation.Standard, IsAppRunning);
            return;
        }

        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, Installation.BridgeName)))
        {
            SetupDialog.Run(Installation.Standard, IsAppRunning, () => StartApp(Installation.Standard.AppPath));
            return;
        }

        using var only = OnlyOne.TryTake(AppLockName);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        if (only is null)
        {
            show.Set(); // The one that runs shows its window.
            return;
        }

        var log = new LogFile(Path.Combine(SourceOptions.DefaultDirectory, "live.log"), TimeProvider.System);
        syncTime = LoadOptions().SyncTime;
        using var app = new TrayApp(RunAsync, () => LoadOptions().Depiction, d => ConfigFile.SaveDepiction(ConfigPath, d), syncTime, SaveSyncTime, LoadOptions().ThinClouds, t => ConfigFile.SaveThinClouds(ConfigPath, t), CloudCut.Standard.Follow, log.Write);
        var waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.ShowWindow(), null, Timeout.Infinite, executeOnlyOnce: false);
        Application.Run(app);
        waiting.Unregister(null);

        async Task RunAsync(Action<WeatherStatus> report, Action<string> say, CancellationToken stop)
        {
            using var sending = OnlyOne.TryTake(LiveWeather.LockName) ?? throw new InvalidOperationException("wxctl is already sending live weather. Stop it, and this app takes over.");
            using var weather = new LiveWeather(SourceOptions.Load(ConfigPath), EngineOptions.Load(ConfigPath));
            await weather.RunAsync(async () => await SimConnectLink.ConnectAsync("OpenWX"), say, (host, engine) => report(WeatherStatus.Of(host, engine)), stop, () => syncTime);
        }
    }

    private static void SaveSyncTime(bool wanted)
    {
        ConfigFile.SaveSyncTime(ConfigPath, wanted);
        syncTime = wanted;
    }

    private static EngineOptions LoadOptions()
    {
        try
        {
            return EngineOptions.Load(ConfigPath);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException)
        {
            // Starting the weather fails for the same reason, and says so.
            return new EngineOptions();
        }
    }

    private static bool IsAppRunning()
    {
        using var free = OnlyOne.TryTake(AppLockName);
        using var earlierFree = OnlyOne.TryTake(EarlierInstallation.AppLockName);
        return free is null || earlierFree is null;
    }

    private static void StartApp(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
}
