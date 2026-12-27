using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Wx.App;
using Wx.Cli;
using Wx.Core;
using Wx.Sim;
using Wx.Sources;

const string Usage = """
    wxctl fetch [ID...] [--cache DIR]               Get the world's METARs, and show how the given airports would be sent to P3D,
                                                    with GFS winds aloft

    wxctl plan --lat N --lon N [--alt FEET] [--ground FEET] [--depiction NAME] [--cache DIR]
                                                    Print the strings that would be sent for a flight starting here
    wxctl run [--minutes N] [--depiction NAME] [--sync-time true|false] [--cache DIR]
                                                    Keep the sim's weather live until Ctrl+C. Needs Prepar3D running with a flight loaded

    wxctl replay [PATH...]                          Fly recorded weather through a stand-in for the sim, in both cloud modes, and fail
                                                    if anything changes too fast (default: the two tracks in tests/fixtures/replay)
    wxctl replay --faults [--seed N] [PATH]         Fly 4 hours in which the network, the disk and the sim fail again and again, and fail
                                                    on any unhandled error, wrong weather or growing memory (default: the ocean track)

    wxctl probe strings [--out DIR]                 Inject test strings, read them back, show the differences (about 2 minutes)
    wxctl probe clouds --label NAME [--out DIR]     Change clouds step by step and measure stutter (about 75 seconds)
    wxctl probe tops [--out DIR]                    Set clouds with tops through our add-on in P3D, and check that they arrive and stay
                                                    (about 45 seconds)
    wxctl probe airports [ID...] [--out DIR] [--cache DIR]
                                                    Set real METARs at the given airports, or the 5 nearest, and compare (about 15 seconds)
    wxctl probe aloft [ID...] [--lift] [--out DIR] [--cache DIR]
                                                    Set METARs with GFS winds above them at the given airports, or the 20 nearest, and compare
                                                    the wind at the aircraft with GFS. --lift takes a parked aircraft up to 39,000 ft in steps,
                                                    holds it there to measure, and puts it back (about 1 minute)

    The probes need Prepar3D running with a flight loaded, and replace the sim's current weather.
    For probe clouds, NAME describes the sim's cloud setting, such as legacy or volumetric.
    For plan and run, it is SingleField (for volumetric clouds) or StationGrid (for legacy clouds).
    """;

var words = new List<string>();
var options = new Dictionary<string, string>();
for (var i = 0; i < args.Length; i++)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal))
    {
        words.Add(args[i]);
    }
    else if (args[i] is "--lift" or "--faults")
    {
        options[args[i]] = "";
    }
    else if (args[i] is "--label" or "--out" or "--cache" or "--lat" or "--lon" or "--alt" or "--ground" or "--minutes" or "--depiction" or "--sync-time" or "--seed" && i + 1 < args.Length)
    {
        options[args[i]] = args[++i];
    }
    else
    {
        return Fail(Usage, 2);
    }
}

var probe = words is ["probe", _, ..] ? words[1] : "";
var stationIds = words.Skip(words is ["fetch", ..] ? 1 : 2).Select(id => id.ToUpperInvariant()).ToArray();
if (words is ["replay", ..] && options.ContainsKey("--faults"))
{
    try
    {
        // One after the other, so that the memory measured belongs to one of them.
        var passed = true;
        foreach (var depiction in Enum.GetValues<Depiction>())
        {
            Console.WriteLine($"faults, {depiction}");
            var command = new EnduranceCommand(words.ElementAtOrDefault(1) ?? Path.Combine("tests", "fixtures", "replay", "ocean"), new SourceOptions(), int.Parse(options.GetValueOrDefault("--seed", "1"), CultureInfo.InvariantCulture));
            passed &= (await command.RunAsync(new EngineOptions { Depiction = depiction }, Console.Out, checkMemory: true)).Passed;
        }

        return passed ? 0 : 1;
    }
    catch (IOException exception)
    {
        return Fail(exception.Message, 1);
    }
}

if (words is ["replay", ..])
{
    var tracks = words.Count > 1 ? words.Skip(1) : [Path.Combine("tests", "fixtures", "replay", "short"), Path.Combine("tests", "fixtures", "replay", "ocean")];
    try
    {
        // They share nothing, so run them side by side and print each when it is done.
        var runs = tracks.SelectMany(t => new[] { (Depiction.SingleField, false), (Depiction.SingleField, true), (Depiction.StationGrid, false) }.Select(d => (Track: t, Depiction: d.Item1, Cut: d.Item2))).Select(run => Task.Run(async () =>
        {
            var text = new StringWriter();
            text.WriteLine($"{Path.GetFileName(run.Track)}, {run.Depiction}{(run.Cut ? ", clouds cut" : "")}");
            var result = await new ReplayCommand(run.Track, new SourceOptions().GfsLevelsHpa).RunAsync(new EngineOptions { Depiction = run.Depiction }, text, cloudsAreCut: run.Cut);
            return (result.Passed, Text: text.ToString());
        })).ToArray();
        var passed = true;
        foreach (var run in runs)
        {
            var (ok, text) = await run;
            Console.WriteLine(text);
            passed &= ok;
        }

        return passed ? 0 : 1;
    }
    catch (IOException exception)
    {
        return Fail(exception.Message, 1);
    }
}

if (words is ["plan"] or ["run"])
{
    try
    {
        var config = Path.Combine(SourceOptions.DefaultDirectory, "config.json");
        var chosenSources = SourceOptions.Load(config);
        chosenSources = options.TryGetValue("--cache", out var folder) ? chosenSources with { CacheDirectory = Path.GetFullPath(folder) } : chosenSources;
        var engineOptions = EngineOptions.Load(config);
        if (options.TryGetValue("--depiction", out var depiction))
        {
            engineOptions = engineOptions with { Depiction = Enum.Parse<Depiction>(depiction, ignoreCase: true) };
        }

        if (options.TryGetValue("--sync-time", out var syncTime))
        {
            engineOptions = engineOptions with { SyncTime = bool.Parse(syncTime) };
        }

        using var live = new LiveCommands(chosenSources, engineOptions, Console.Out);
        if (words is ["plan"])
        {
            if (Option("--lat") is not { } latitudeDeg || Option("--lon") is not { } longitudeDeg)
            {
                return Fail($"plan needs --lat and --lon.\n\n{Usage}", 2);
            }

            await live.PlanAsync(latitudeDeg, longitudeDeg, (Option("--alt") ?? 0) * Units.MetresPerFoot, (Option("--ground") ?? 0) * Units.MetresPerFoot);
            return 0;
        }

        using var only = OnlyOne.TryTake(LiveWeather.LockName);
        if (only is null)
        {
            return Fail("Live weather is already on, in the tray app or another wxctl. Stop that first.", 1);
        }

        using var stop = Option("--minutes") is { } minutes ? new CancellationTokenSource(TimeSpan.FromMinutes(minutes)) : new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        bool Stop()
        {
            stop.Cancel();
            return true;
        }

        // Closing the window or signing out: stop properly, for which Windows allows a few seconds.
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => c.Cancel = Stop());
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => c.Cancel = Stop());
        await live.RunAsync(async () => await SimConnectLink.ConnectAsync("P3D Live Weather"), stop.Token);
        return 0;
    }
    catch (Exception exception) when (exception is SimDisconnectedException or SourceUnavailableException or JsonException or ArgumentException or FormatException)
    {
        return Fail(exception.Message, 1);
    }
    catch (DllNotFoundException)
    {
        return Fail("WxBridge.dll is missing. Run ./build.ps1 on a PC with the Prepar3D SDK.", 1);
    }

    double? Option(string key) => options.TryGetValue(key, out var text) ? double.Parse(text, CultureInfo.InvariantCulture) : null;
}

if (words is not (["fetch", ..] or ["probe", "strings" or "clouds" or "tops"] or ["probe", "airports" or "aloft", ..]))
{
    return Fail(Usage, 2);
}

if (probe == "clouds" && !options.ContainsKey("--label"))
{
    return Fail($"probe clouds needs --label.\n\n{Usage}", 2);
}

MetarSnapshot? metars = null;
ModelAtmosphere? model = null;
if (probe is "" or "airports" or "aloft")
{
    try
    {
        var sources = SourceOptions.Load(Path.Combine(SourceOptions.DefaultDirectory, "config.json"));
        var chosen = options.TryGetValue("--cache", out var cache) ? sources with { CacheDirectory = Path.GetFullPath(cache) } : sources;
        metars = await FetchCommand.LoadAsync(chosen, Console.Out);
        if (probe == "aloft" || (probe == "" && stationIds.Length > 0))
        {
            model = await FetchCommand.LoadModelAsync(chosen, Console.Out);
        }
    }
    catch (SourceUnavailableException exception)
    {
        return Fail($"No weather data: {exception.Message}", 1);
    }
    catch (JsonException exception)
    {
        return Fail($"config.json is not valid: {exception.Message}", 1);
    }

    if (probe == "")
    {
        return model is null || FetchCommand.Show(metars, model, stationIds, Console.Out) ? 0 : 1;
    }

    if (stationIds.FirstOrDefault(id => metars.Reports.All(r => r.Metar.StationId != id)) is { } unknown)
    {
        return Fail($"{unknown}: no current METAR", 1);
    }
}

SimConnectLink link;
try
{
    link = await SimConnectLink.ConnectAsync("P3D Live Weather probe");
}
catch (SimDisconnectedException exception)
{
    return Fail(exception.Message, 1);
}
catch (DllNotFoundException)
{
    return Fail("WxBridge.dll is missing. Run ./build.ps1 on a PC with the Prepar3D SDK.", 1);
}

var report = new ProbeReport(Console.Out);
var second = TimeSpan.FromSeconds(1);
var exitCode = 0;
await using (link)
{
    var session = new ProbeSession(link, second);
    var pump = session.PumpAsync();
    try
    {
        var sim = await session.Opened.WaitAsync(second * 10);
        report.Line($"# Probe {probe} {options.GetValueOrDefault("--label")}".TrimEnd());
        report.Line($"{sim.Application} {sim.Version}, {DateTime.UtcNow:yyyy-MM-dd HH:mm}Z");
        var start = await session.FirstState.WaitAsync(second * 30);
        report.Line($"aircraft at {start.LatitudeDeg:F4}, {start.LongitudeDeg:F4}, {start.AltitudeM:F0} m, ground {start.GroundAltitudeM:F0} m");
        switch (probe)
        {
            case "clouds":
                await new CloudProbe(session, report, second).RunAsync();
                break;
            case "tops":
                exitCode = await new TopsProbe(session, report, second).RunAsync() ? 0 : 1;
                break;
            case "strings":
                await new StringProbe(session, report, second).RunAsync();
                break;
            case "aloft":
                var around = stationIds.Length > 0
                    ? [.. stationIds.Select(id => metars!.Reports.First(r => r.Metar.StationId == id))]
                    : AloftProbe.ChooseNearest(metars!, GeoPoint.FromDegrees(start.LatitudeDeg, start.LongitudeDeg), 20);
                var time = DateTimeOffset.UtcNow;
                exitCode = await new AloftProbe(session, report, second, around, point => model!.ProfileAt(point, time), options.ContainsKey("--lift")).RunAsync() ? 0 : 1;
                break;
            default:
                var airports = stationIds.Length > 0
                    ? [.. stationIds.Select(id => metars!.Reports.First(r => r.Metar.StationId == id))]
                    : AirportProbe.ChooseNearest(metars!, GeoPoint.FromDegrees(start.LatitudeDeg, start.LongitudeDeg), 5);
                exitCode = await new AirportProbe(session, report, second, airports).RunAsync() ? 0 : 1;
                break;
        }

        report.Heading("Other events");
        report.Line($"weather modes reported: {string.Join(", ", session.Modes)}");
        foreach (var exception in session.Unattributed)
        {
            report.Line($"unattributed: {exception.Name}, packet {exception.PacketId}, parameter {exception.ParameterIndex}");
        }
    }
    catch (Exception exception) when (exception is SimDisconnectedException or TimeoutException)
    {
        report.Line($"STOPPED: {(exception is TimeoutException ? "the sim did not answer. Is a flight loaded and unpaused?" : exception.Message)}");
        exitCode = 1;
    }

    if (pump.IsFaulted)
    {
        await pump;
    }
}

var directory = Path.GetFullPath(options.GetValueOrDefault("--out", Path.Combine("out", "probe")));
Directory.CreateDirectory(directory);
var name = string.Concat($"{probe}-{options.GetValueOrDefault("--label")}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.md".Split(Path.GetInvalidFileNameChars()));
var path = Path.Combine(directory, name);
File.WriteAllText(path, report.Text);
Console.WriteLine($"\nSaved to {path}\nThe probe replaced your weather. Pick a weather theme in the sim to restore it.");
return exitCode;

static int Fail(string message, int exitCode)
{
    Console.Error.WriteLine(message);
    return exitCode;
}
