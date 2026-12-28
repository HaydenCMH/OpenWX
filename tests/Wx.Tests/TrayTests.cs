using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Wx.App;
using Wx.Cli;
using Wx.Core;
using Wx.Sim;
using Wx.Tray;

namespace Wx.Tests;

/// <summary>The tray app, its settings and its setup. Setup works in a folder of its own here.</summary>
public sealed class TrayTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 21, 30, 0, TimeSpan.Zero);
    private readonly string folder = Directory.CreateTempSubdirectory("wx-tray-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task TheStatusFollowsTheHost()
    {
        var clock = new VirtualClock(Now);
        var state = new AircraftState(32.9, -97, 200, 200, 10 * Units.MpsPerKnot, Math.PI / 2, 293.15, 101_325);
        var sim = new FakeSimLink(state);
        var options = new EngineOptions();
        var engine = new WeatherEngine(options, new SingleField(options));
        var world = GribTests.State(GribTests.Sample009);
        var (link, data) = ((ISimLink?)null, new TaskCompletionSource<WeatherData>());
        await using var host = new WeatherHost(() => link is null ? throw new SimDisconnectedException("not running") : Task.FromResult(link), engine, _ => data.Task, clock, _ => { });

        Assert.Equal(WeatherState.WaitingForSim, await AfterAsync(1));
        link = sim;
        Assert.Equal(WeatherState.GettingWeather, await AfterAsync(6));
        data.SetResult(new WeatherData([Report("KFAR", 34), Report("KAAA", 33)], new ModelAtmosphere(world, world), ["using old METARs: no network"]));
        Assert.Equal(WeatherState.Live, await AfterAsync(10));

        var status = WeatherStatus.Of(host, engine);
        Assert.Equal("KAAA", status.Nearest!.Metar.StationId);
        Assert.Equal(6, status.NearestDistanceM / Units.MetresPerNauticalMile, 0.1); // A tenth of a degree of latitude is 6 NM.
        Assert.Equal("wind 090 at 10 kt, 20 °C, 1013 hPa", status.AtAircraft);
        Assert.Null(status.AddOnWorks);
        Assert.Contains(("Cloud add-on", "Waiting for its first answer"), status.Lines(Now));
        Assert.Contains(("Cloud add-on", "–"), new WeatherStatus(WeatherState.Stopped).Lines(Now)); // It is not asked then.
        Assert.True(status.NeedsAttention);
        Assert.Contains(("Problem", "using old METARs: no network"), status.Lines(Now));
        Assert.Contains(status.Lines(Now), l => l.Value.EndsWith("6 NM away, 30 min old", StringComparison.Ordinal));

        sim.Say(new CloudTopsChanged(false));
        await AfterAsync(1);
        Assert.False(WeatherStatus.Of(host, engine).AddOnWorks);
        sim.Say(new WeatherModeChanged(WeatherMode.Custom));
        Assert.Equal(WeatherState.LeftAlone, await AfterAsync(1));
        sim.Quit(crashed: false);
        Assert.Equal(WeatherState.WaitingForSim, await AfterAsync(1));
        Assert.Null(WeatherStatus.Of(host, engine).AddOnWorks);

        async Task<WeatherState> AfterAsync(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                if (host.IsConnected || link is not null)
                {
                    sim.Say(state);
                }

                clock.Advance(TimeSpan.FromSeconds(1));
                await host.TickAsync(CancellationToken.None);
                await Task.Delay(5);
            }

            return WeatherStatus.Of(host, engine).State;
        }
    }

    [Fact]
    public async Task TheRunnerNeverRunsTwiceAndTriesAgainAfterAFault()
    {
        var (now, most, starts) = (0, 0, 0);
        var log = new List<string>();
        var live = new SemaphoreSlim(0);
        await using var runner = new LiveRunner(
            async (report, stop) =>
            {
                most = Math.Max(most, Interlocked.Increment(ref now));
                try
                {
                    if (++starts <= 2)
                    {
                        throw new InvalidOperationException("no luck");
                    }

                    report(new WeatherStatus(WeatherState.Live));
                    live.Release();
                    await Task.Delay(Timeout.Infinite, stop);
                }
                finally
                {
                    await Task.Delay(20, CancellationToken.None); // Stopping takes a moment.
                    Interlocked.Decrement(ref now);
                }
            },
            log.Add,
            TimeSpan.FromMilliseconds(10));

        Assert.Equal(WeatherState.Stopped, runner.Status.State);
        runner.Start();
        runner.Start();
        Assert.True(await live.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WeatherState.Live, runner.Status.State);
        Assert.Equal(["no luck"], log); // Twice the same is told once.
        await runner.StopAsync();
        Assert.Equal((WeatherState.Stopped, false, 0), (runner.Status.State, runner.IsOn, now));
        runner.Start();
        Assert.True(await live.WaitAsync(TimeSpan.FromSeconds(10)));
        await runner.StopAsync();
        Assert.Equal((1, 4), (most, starts));
    }

    [Fact]
    public void OnlyOneHoldsALock()
    {
        var name = $@"Local\WxTests.{Guid.NewGuid()}";
        using (var first = OnlyOne.TryTake(name))
        {
            Assert.NotNull(first);
            Assert.Null(OnlyOne.TryTake(name));
        }

        using var next = OnlyOne.TryTake(name);
        Assert.NotNull(next);
    }

    [Fact]
    public void SavingASettingKeepsTheOthers()
    {
        var path = Path.Combine(folder, "new", "config.json");
        ConfigFile.SaveDepiction(path, Depiction.StationGrid);
        Assert.Equal(Depiction.StationGrid, EngineOptions.Load(path).Depiction);

        File.WriteAllText(path, """{ "MaxStations": 12, "Mine": [1], "Depiction": "StationGrid" }""");
        ConfigFile.SaveDepiction(path, Depiction.SingleField);
        Assert.Equal((12, Depiction.SingleField), (EngineOptions.Load(path).MaxStations, EngineOptions.Load(path).Depiction));
        Assert.False(EngineOptions.Load(path).SyncTime); // Off unless asked for.
        ConfigFile.SaveSyncTime(path, true);
        Assert.True(EngineOptions.Load(path).ThinClouds); // On unless turned off.
        ConfigFile.SaveThinClouds(path, false);
        Assert.False(EngineOptions.Load(path).ThinClouds);
        Assert.Equal((true, Depiction.SingleField), (EngineOptions.Load(path).SyncTime, EngineOptions.Load(path).Depiction));
        Assert.Contains("\"Mine\"", File.ReadAllText(path), StringComparison.Ordinal);

        File.WriteAllText(path, "{ broken");
        Assert.ThrowsAny<JsonException>(() => ConfigFile.SaveDepiction(path, Depiction.StationGrid));
        Assert.Equal("{ broken", File.ReadAllText(path));
    }

    [Fact]
    public void TheLogStaysSmallAndNeverThrows()
    {
        var path = Path.Combine(folder, "live.log");
        var log = new LogFile(path, new VirtualClock(Now));
        File.WriteAllText(path, new string('x', (int)LogFile.LargestBytes + 1));
        log.Write("after");
        Assert.Equal($"2026-12-23 21:30:00Z after{Environment.NewLine}", File.ReadAllText(path));
        Assert.True(File.Exists(path + ".old"));
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        log.Write("lost");
    }

    [Fact]
    public void SetupInstallsUpdatesAndRemovesOnlyItsOwnFiles()
    {
        var (data, addOn) = (Path.Combine(folder, "data"), Path.Combine(folder, "add-ons", "ours"));
        var shortcut = Path.Combine(folder, "Start", "OpenWX.lnk");
        var (clouds, simRuns) = (Path.Combine(folder, "clouds.cfg"), false);
        var cut = new CloudCut(clouds, Path.Combine(data, "clouds.original.cfg"), () => simRuns);
        using var registry = PrivateRegistry();
        var setup = new Installation(data, addOn, new WindowsEntries(shortcut, registry), cut);
        var version = 1;
        const string TheirClouds = "[Stratus]\ndistribution_base_layer = 0.5\ndistribution_transition = 0.25\nupper_density = 0.25\n[Cumulus]\ndistribution_base_layer = 0.5\ndistribution_transition = 0.25\nupper_density = 0.75\n";
        File.WriteAllText(clouds, TheirClouds);
        Assert.Equal(CloudCutState.InPlace, cut.Follow(wanted: true));
        Assert.False(setup.IsInstalled);
        setup.Install(Open, "1.2.3");
        Assert.True(setup.IsInstalled);
        Assert.Equal(["add-on.xml", "WxClouds.dll"], Names(addOn));
        Assert.Equal(["OpenWX.exe", "WxBridge.dll"], Names(Path.Combine(data, "app")));
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!; // Reads it independently of our code.
        Assert.Equal(setup.AppPath, (string)windows.CreateShortcut(shortcut).TargetPath, ignoreCase: true);
        using (var entry = registry.OpenSubKey(WindowsEntries.KeyPath)!)
        {
            Assert.Equal(("OpenWX", "1.2.3", $"\"{setup.AppPath}\" --uninstall"), (entry.GetValue("DisplayName"), entry.GetValue("DisplayVersion"), entry.GetValue("UninstallString")));
        }

        // P3D holds the add-on open. The same version again is fine, and another one is not.
        using (new FileStream(Path.Combine(addOn, "WxClouds.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            setup.Install(Open, "1.2.3");
            version = 2;
            Assert.Contains("Close Prepar3D", Assert.Throws<SetupException>(() => setup.Install(Open, "1.2.3")).Message, StringComparison.Ordinal);
            Assert.Equal("OpenWX.exe 1", File.ReadAllText(setup.AppPath)); // Not half an update.
            Assert.Throws<SetupException>(() => setup.Uninstall(alsoData: true, null));
            Assert.True(setup.IsInstalled);
            Assert.True(File.Exists(shortcut)); // To try again from.
        }

        setup.Install(Open, "1.2.3");
        Assert.Equal("OpenWX.exe 2", File.ReadAllText(setup.AppPath));
        Assert.Equal("WxClouds.dll 2", File.ReadAllText(Path.Combine(addOn, "WxClouds.dll")));

        File.WriteAllText(Path.Combine(data, "config.json"), "{}");
        File.WriteAllText(Path.Combine(addOn, "note.txt"), "the user's");
        cut.Follow(wanted: true); // The attempt that failed above had put it back already.
        simRuns = true;
        Assert.Contains("Close Prepar3D", Assert.Throws<SetupException>(() => setup.Uninstall(alsoData: false, null)).Message, StringComparison.Ordinal);
        Assert.True(setup.IsInstalled);
        Assert.True(cut.IsApplied);
        simRuns = false;
        setup.Uninstall(alsoData: false, null);
        Assert.Equal(TheirClouds, File.ReadAllText(clouds));
        Assert.False(setup.IsInstalled);
        Assert.False(File.Exists(shortcut));
        Assert.Null(registry.OpenSubKey(WindowsEntries.KeyPath));
        Assert.Equal(["note.txt"], Names(addOn));
        Assert.Equal(["config.json"], Names(data));
        Assert.False(Directory.Exists(Path.Combine(data, "app")));

        Directory.CreateDirectory(Path.Combine(data, "cache", "gfs"));
        setup.Uninstall(alsoData: true, null);
        Assert.False(Directory.Exists(data));
        setup.Uninstall(alsoData: true, null); // Nothing left to do.

        Stream Open(string name) => new MemoryStream(Encoding.UTF8.GetBytes($"{name} {version}"));
        static string[] Names(string path) => [.. Directory.GetFiles(path).Select(f => Path.GetFileName(f)).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Up to 0.7.1 the app had another name and other folders.</summary>
    [Fact]
    public void SetupReplacesTheAppUnderItsOldName()
    {
        var (oldData, oldAddOn, oldShortcut) = (Path.Combine(folder, "old"), Path.Combine(folder, "add-ons", "old"), Path.Combine(folder, "old.lnk"));
        var (data, clouds, simRuns) = (Path.Combine(folder, "new"), Path.Combine(folder, "clouds.cfg"), false);
        const string TheirClouds = "[Stratus]\ndistribution_base_layer = 0.5\ndistribution_transition = 0.25\nupper_density = 0.25\n[Cumulus]\ndistribution_base_layer = 0.5\ndistribution_transition = 0.25\nupper_density = 0.75\n";
        File.WriteAllText(clouds, TheirClouds);
        const string BackupName = "VolumetricClouds.original.cfg"; // As 0.7.1 called it.
        new CloudCut(clouds, Path.Combine(oldData, BackupName), () => simRuns).Follow(wanted: true);
        foreach (var file in new[] { Path.Combine(oldData, "app", "P3DLiveWeather.exe"), Path.Combine(oldData, "app", "WxBridge.dll"), Path.Combine(oldData, "cache", "a.gz"), Path.Combine(oldAddOn, "WxClouds.dll"), Path.Combine(oldAddOn, "add-on.xml") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "old");
        }

        File.WriteAllText(Path.Combine(oldData, "config.json"), """{ "SyncTime": true }""");
        using var registry = PrivateRegistry();
        var oldEntries = new WindowsEntries(oldShortcut, registry, EarlierInstallation.KeyPath);
        oldEntries.Add(Path.Combine(oldData, "app", "P3DLiveWeather.exe"), "0.7.1");
        var cut = new CloudCut(clouds, Path.Combine(data, BackupName), () => simRuns);
        var setup = new Installation(data, Path.Combine(folder, "add-ons", "new"), new WindowsEntries(Path.Combine(folder, "new.lnk"), registry), cut, new EarlierInstallation(oldData, oldAddOn, oldEntries));
        Assert.True(setup.ReplacesEarlier);

        // P3D runs with the old add-on, so nothing may change yet.
        using (new FileStream(Path.Combine(oldAddOn, "WxClouds.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("Close Prepar3D", Assert.Throws<SetupException>(Install).Message, StringComparison.Ordinal);
            Assert.False(setup.IsInstalled);
            Assert.True(File.Exists(Path.Combine(oldData, "config.json")));
        }

        // The old app is still open. The next try finishes what this one began.
        using (new FileStream(Path.Combine(oldData, "app", "P3DLiveWeather.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<SetupException>(Install);
        }

        Install();
        Assert.True(setup.IsInstalled);
        Assert.False(setup.ReplacesEarlier);
        Assert.False(Directory.Exists(oldData) || Directory.Exists(oldAddOn) || File.Exists(oldShortcut));
        Assert.Null(registry.OpenSubKey(EarlierInstallation.KeyPath));
        using (var entry = registry.OpenSubKey(WindowsEntries.KeyPath))
        {
            Assert.NotNull(entry);
        }

        Assert.True(EngineOptions.Load(Path.Combine(data, "config.json")).SyncTime);

        // The new app knows the cloud settings that are the user's own.
        Assert.Equal(CloudCutState.InPlace, cut.Follow(wanted: true));
        Assert.True(cut.IsApplied);
        setup.Uninstall(alsoData: true, null);
        Assert.Equal(TheirClouds, File.ReadAllText(clouds));
        Assert.False(Directory.Exists(data));

        void Install() => setup.Install(name => new MemoryStream(Encoding.UTF8.GetBytes(name)), "0.8.0");
    }

    /// <summary>Windows' list of apps starts the installed app to uninstall it. This stands in for it with a file held open.</summary>
    [Fact]
    public async Task TheInstalledAppCanRemoveItself()
    {
        var data = Path.Combine(folder, "odd & 100% name", "OpenWX");
        using var registry = PrivateRegistry();
        var setup = new Installation(data, Path.Combine(folder, "add-ons", "ours"), new WindowsEntries(Path.Combine(folder, "a.lnk"), registry), new CloudCut(Path.Combine(folder, "none.cfg"), Path.Combine(folder, "none.original.cfg"), () => false));
        setup.Install(name => new MemoryStream(Encoding.UTF8.GetBytes(name)), "1.2.3");
        System.Diagnostics.Process? remover;
        using (new FileStream(setup.AppPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(setup.Uninstall(alsoData: true, setup.AppPath));
            Assert.True(setup.IsInstalled);
            remover = setup.RemoveAppAfterExit();
            await Task.Delay(500);
            Assert.True(setup.IsInstalled);
        }

        using (remover)
        {
            await remover!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        }

        Assert.False(Directory.Exists(data));
        Assert.True(Directory.Exists(Path.GetDirectoryName(data)));
    }

    /// <summary>Draws the window without showing it. The picture is left beside the tests, to look at.</summary>
    [Fact]
    public void TheWindowShowsTheStatus()
    {
        Exception? fault = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new StatusWindow(Depiction.StationGrid, syncTime: false, thinClouds: true) { TopLevel = false };
                var chosen = new List<Depiction>();
                window.DepictionChosen += chosen.Add;
                window.Visible = true;
                window.ShowDepiction(Depiction.SingleField);
                Assert.Empty(chosen); // Only the user's choice counts.
                window.ShowStatus(
                    new WeatherStatus(WeatherState.Live)
                    {
                        Nearest = Report("KAAA", 33),
                        NearestDistanceM = 11_112,
                        ModelCycleUtc = Now.AddHours(-9.5),
                        AddOnWorks = true,
                        AtAircraft = "wind 090 at 10 kt, 20 °C, 1013 hPa",
                    },
                    isOn: true,
                    Now);
                window.ShowCut(thinClouds: true, CloudCutState.WaitingForSimToClose);
                window.AddLog(Now, "Connected to Prepar3D.");
                window.PerformLayout();
                Draw(window, "status-window.png");

                // However small the user makes it, and however much it says, the button and some of the log can be seen.
                window.Size = new System.Drawing.Size(1, 1);
                window.ShowStatus(new WeatherStatus(WeatherState.LeftAlone) { Nearest = Report("KAAA", 33), AddOnWorks = false, Problem = string.Concat(Enumerable.Repeat("using old METARs, as there is no network. ", 6)) }, isOn: true, Now);
                window.PerformLayout();
                Draw(window, "status-window-small.png");
                var button = window.RectangleToClient(ScreenBox(All(window).OfType<System.Windows.Forms.Button>().Single()));
                var log = window.RectangleToClient(ScreenBox(All(window).OfType<System.Windows.Forms.TextBox>().Single()));
                Assert.True(window.ClientRectangle.Contains(button), $"{button} in {window.ClientRectangle}");
                Assert.True(log.Height > 40 && log.Bottom <= button.Top, $"{log} above {button}");
                var version = window.RectangleToClient(ScreenBox(All(window).OfType<System.Windows.Forms.Label>().Single(l => l.Text == $"Version {StatusWindow.Version}")));
                Assert.True(window.ClientRectangle.Contains(version) && version.Right <= button.Left && version.Top >= log.Bottom, $"{version} left of {button}");
                Assert.Matches(@"^\d+\.\d+\.\d+$", StatusWindow.Version);
                Assert.Equal("OpenWX for P3D", window.Text);
                window.ShowStatus(new WeatherStatus(WeatherState.Live) { ModelCycleUtc = Now.AddHours(-9.5) }, isOn: true, Now);
                using var question = new QuestionWindow("Uninstall OpenWX?", "This removes the app and its add-on for Prepar3D.", "Also remove settings, the log and downloaded weather", "Uninstall", "Cancel") { TopLevel = false };
                question.Visible = true;
                Draw(question, "question-window.png");
                var texts = All(window).Select(c => c.Text).ToArray();
                Assert.Contains("Live weather is on", texts);
                Assert.Contains("Stop live weather", texts);
                Assert.Contains("21:30:00Z Connected to Prepar3D.", texts);
                Assert.Contains("GFS run of Wed 12Z", texts);
                Assert.Contains("Volumetric: one sky, with all cloud layers", texts);
                Assert.Equal(["Volumetric: one sky, with all cloud layers"], All(window).OfType<System.Windows.Forms.RadioButton>().Where(b => b.Checked).Select(b => b.Text));
                All(window).OfType<System.Windows.Forms.RadioButton>().Single(b => !b.Checked).Checked = true;
                var synced = new List<bool>();
                window.SyncTimeChosen += synced.Add;
                window.ShowSyncTime(true);
                Assert.Empty(synced);
                var thinner = new List<bool>();
                window.ThinCloudsChosen += thinner.Add;
                var boxes = All(window).OfType<System.Windows.Forms.CheckBox>().ToArray();
                Assert.Equal([true, true], boxes.Select(b => b.Checked));
                boxes.Single(b => b.Text.StartsWith("Keep P3D", StringComparison.Ordinal)).Checked = false;
                Assert.Equal((1, 0), (synced.Count, thinner.Count));
                boxes.Single(b => b.Text.StartsWith("Thinner", StringComparison.Ordinal)).Checked = false;
                Assert.Equal([false], thinner);
                Assert.Equal([false], synced);
                Assert.Equal([Depiction.StationGrid], chosen); // Told once, not once for each of the two.
            }
            catch (Exception exception)
            {
                fault = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(fault);

        static void Draw(System.Windows.Forms.Form form, string name)
        {
            using var picture = new System.Drawing.Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.Size));
            picture.Save(Path.Combine(AppContext.BaseDirectory, name), ImageFormat.Png);
        }

        static System.Drawing.Rectangle ScreenBox(System.Windows.Forms.Control control) => control.Parent!.RectangleToScreen(control.Bounds);

        static IEnumerable<System.Windows.Forms.Control> All(System.Windows.Forms.Control root) =>
            root.Controls.Cast<System.Windows.Forms.Control>().SelectMany(c => All(c).Prepend(c));
    }

    /// <summary>A registry of our own in a file, so that nothing is written to the user's.</summary>
    private RegistryKey PrivateRegistry()
    {
        const int AllAccess = 0xF003F;
        Assert.Equal(0, RegLoadAppKey(Path.Combine(folder, "registry.dat"), out var handle, AllAccess, 0, 0));
        return RegistryKey.FromHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegLoadAppKeyW")]
    private static extern int RegLoadAppKey(string file, out SafeRegistryHandle key, int access, int options, int reserved);

    private static SurfaceReport Report(string id, double latitudeDeg)
    {
        var text = $"METAR {id} 232100Z 09010KT 10SM BKN014 20/10 A2992";
        return new SurfaceReport(MetarParser.Parse(text).Metar, GeoPoint.FromDegrees(latitudeDeg, -97), 200, Now.AddMinutes(-30), text);
    }
}
