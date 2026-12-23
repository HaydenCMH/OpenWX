using Wx.Cli;
using Wx.Sim;

const string Usage = """
    wxctl probe strings [--out DIR]                 Inject test strings, read them back, show the differences (about 2 minutes)
    wxctl probe clouds --label NAME [--out DIR]     Change clouds step by step and measure stutter (about 75 seconds)

    Both need Prepar3D running with a flight loaded, and both replace the sim's current weather.
    NAME describes the sim's cloud setting, such as legacy or volumetric.
    """;

if (args is not ["probe", "strings" or "clouds", ..])
{
    Console.Error.WriteLine(args is ["plan" or "fetch" or "replay", ..] ? $"'{args[0]}' is not built yet.\n\n{Usage}" : Usage);
    return 2;
}

var options = new Dictionary<string, string>();
for (var i = 2; i < args.Length; i += 2)
{
    if (args[i] is not ("--label" or "--out") || i + 1 == args.Length)
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    options[args[i]] = args[i + 1];
}

var clouds = args[1] == "clouds";
if (clouds && !options.ContainsKey("--label"))
{
    Console.Error.WriteLine($"probe clouds needs --label.\n\n{Usage}");
    return 2;
}

SimConnectLink link;
try
{
    link = await SimConnectLink.ConnectAsync("P3D Live Weather probe");
}
catch (SimDisconnectedException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (DllNotFoundException)
{
    Console.Error.WriteLine("WxBridge.dll is missing. Run ./build.ps1 on a PC with the Prepar3D SDK.");
    return 1;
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
        report.Line($"# Probe {args[1]} {options.GetValueOrDefault("--label")}".TrimEnd());
        report.Line($"{sim.Application} {sim.Version}, {DateTime.UtcNow:yyyy-MM-dd HH:mm}Z");
        var start = await session.FirstState.WaitAsync(second * 30);
        report.Line($"aircraft at {start.LatitudeDeg:F4}, {start.LongitudeDeg:F4}, {start.AltitudeM:F0} m, ground {start.GroundAltitudeM:F0} m");
        await (clouds ? new CloudProbe(session, report, second).RunAsync() : new StringProbe(session, report, second).RunAsync());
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
var name = string.Concat($"{args[1]}-{options.GetValueOrDefault("--label")}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.md".Split(Path.GetInvalidFileNameChars()));
var path = Path.Combine(directory, name);
File.WriteAllText(path, report.Text);
Console.WriteLine($"\nSaved to {path}\nThe probe replaced your weather. Pick a weather theme in the sim to restore it.");
return exitCode;
