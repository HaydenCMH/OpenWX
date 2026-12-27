using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>A track, and the weather data around it as it arrived that day.</summary>
internal sealed partial class Recording
{
    public const string MetarHeader = "raw_text,station_id,observation_time,latitude,longitude,elevation_m,receipt_time";

    // How long after its nominal time each GFS run was complete. The 06Z and 12Z runs of the fixtures' day took 3 h 34-36 min.
    public static readonly TimeSpan ModelDelay = TimeSpan.FromMinutes(216);

    // The SIGMETs were captured a day after the flights, so their times are moved back a day.
    private const long SigmetsLateS = 86_400;

    private readonly List<ModelState> models;

    /// <param name="prefix">Path and start of the file names, such as tests/fixtures/replay/short.</param>
    /// <exception cref="FileNotFoundException">There is no such recording.</exception>
    public Recording(string prefix, IReadOnlyList<int> levelsHpa)
    {
        Track = [.. Rows($"{prefix}-track.csv").Select(r => (Time(r[0]), GeoPoint.FromDegrees(Number(r[1]), Number(r[2])), Number(r[3]), Number(r[4])))];
        Sites = StationSiteReader.Complete(Rows($"{prefix}-sites.csv").Select(r => (r[0], GeoPoint.FromDegrees(Number(r[1]), Number(r[2])), (double?)Number(r[3]))));
        Metars = ReadMetars($"{prefix}-metars.csv.gz");
        ModelFiles = [.. Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(prefix))!, Path.GetFileName(prefix) + "-gfs-*.grib2").Order(StringComparer.Ordinal).Select(File.ReadAllBytes)];
        SigmetFile = ReadSigmets(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(prefix))!, "sigmets.json.gz"));
        models = [.. ModelFiles.Select(f => new ModelState(GribDecoder.DecodeAll(f), levelsHpa))];
    }

    public IReadOnlyList<(DateTimeOffset Time, GeoPoint Point, double AltitudeM, double GroundM)> Track { get; }

    /// <summary>In the order they were received. Line is the original row of the file.</summary>
    public IReadOnlyList<(DateTimeOffset Received, SurfaceReport Report, string Line)> Metars { get; }

    public IReadOnlyList<StationSite> Sites { get; }

    public IReadOnlyList<byte[]> ModelFiles { get; }

    /// <summary>Real SIGMETs, as uncompressed JSON.</summary>
    public byte[] SigmetFile { get; }

    /// <summary>P3D does not have every airport we know of. Around Des Moines it lacked most with a digit in their ID.</summary>
    public static bool IsInSim(string id) => !id.Any(char.IsAsciiDigit);

    /// <summary>The flight at any time, given the row of the track it is in.</summary>
    public AircraftState StateAt(DateTimeOffset now, int row)
    {
        var (a, b) = (Track[row], Track[Math.Min(row + 1, Track.Count - 1)]);
        var weight = b.Time > a.Time ? Math.Clamp((now - a.Time) / (b.Time - a.Time), 0, 1) : 0;
        var distanceM = a.Point.DistanceM(b.Point);
        var bearing = Math.Atan2(
            Math.Sin(b.Point.LongitudeRad - a.Point.LongitudeRad) * Math.Cos(b.Point.LatitudeRad),
            (Math.Cos(a.Point.LatitudeRad) * Math.Sin(b.Point.LatitudeRad)) - (Math.Sin(a.Point.LatitudeRad) * Math.Cos(b.Point.LatitudeRad) * Math.Cos(b.Point.LongitudeRad - a.Point.LongitudeRad)));
        var point = distanceM > 1 ? a.Point.Toward(bearing, distanceM * weight) : a.Point;
        var (altitudeM, groundM) = (double.Lerp(a.AltitudeM, b.AltitudeM, weight), double.Lerp(a.GroundM, b.GroundM, weight));
        return new AircraftState(
            point.LatitudeDeg, point.LongitudeDeg, altitudeM, groundM, 0, 0, 288, 101_325, bearing, altitudeM - groundM < 5, distanceM / Math.Max(1, (b.Time - a.Time).TotalSeconds));
    }

    /// <summary>The newest run that was out by then and covers the time, as <see cref="Wx.Sources.GfsSource"/> would pick.</summary>
    public ModelAtmosphere ModelAt(DateTimeOffset now)
    {
        var pair = models.GroupBy(m => m.CycleUtc).Where(g => g.Key + ModelDelay <= now).OrderByDescending(g => g.Key)
            .Select(g => (Earlier: g.LastOrDefault(m => m.ValidUtc <= now), Later: g.FirstOrDefault(m => m.ValidUtc > now)))
            .First(p => p is { Earlier: not null, Later: not null });
        return new ModelAtmosphere(pair.Earlier!, pair.Later!);
    }

    [GeneratedRegex(@"(?<=""validTime(From|To)"":\s*)\d+")]
    private static partial Regex ValidTime();

    private static byte[] ReadSigmets(string path)
    {
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        return Encoding.UTF8.GetBytes(ValidTime().Replace(
            reader.ReadToEnd(), m => (long.Parse(m.Value, CultureInfo.InvariantCulture) - SigmetsLateS).ToString(CultureInfo.InvariantCulture)));
    }

    private static List<(DateTimeOffset, SurfaceReport, string)> ReadMetars(string path)
    {
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        reader.ReadLine();
        var found = new List<(DateTimeOffset, SurfaceReport, string)>();
        while (reader.ReadLine() is { } line)
        {
            // One at a time, to keep each report with the time it was received.
            foreach (var report in MetarCsvReader.Read(new StringReader($"{MetarHeader}\n{line}")).Reports)
            {
                found.Add((Time(line[(line.LastIndexOf(',') + 1)..]), report, line));
            }
        }

        return found;
    }

    private static IEnumerable<string[]> Rows(string path) => File.ReadLines(path).Skip(1).Select(l => l.Split(','));

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
