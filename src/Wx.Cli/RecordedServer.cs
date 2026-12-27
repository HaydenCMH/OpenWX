using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Wx.Core;

namespace Wx.Cli;

internal enum NetworkState
{
    /// <summary>One request in twenty goes wrong.</summary>
    Normal,

    /// <summary>Every answer is wrong in some way.</summary>
    Broken,

    /// <summary>No server can be reached.</summary>
    Down,
}

/// <summary>Answers for the weather servers out of a recording, with what each of them had at the time.</summary>
internal sealed partial class RecordedServer(Recording recording, TimeProvider clock, Random random) : HttpMessageHandler
{
    private const double FaultShare = 0.05;

    private readonly Lock gate = new();
    private readonly Dictionary<(DateTimeOffset Cycle, int Hour), (byte[] Bytes, string Index)> models = recording.ModelFiles.Select(Describe).ToDictionary(m => m.Key, m => (m.Bytes, m.Index));

    public NetworkState Network { get; set; }

    public int Requests { get; private set; }

    public int Faults { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Downloads run side by side.
        lock (gate)
        {
            Requests++;
            var fault = Network == NetworkState.Broken || (Network == NetworkState.Normal && random.NextDouble() < FaultShare);
            if (Network == NetworkState.Down)
            {
                Faults++;
                throw new HttpRequestException("No such host is known.");
            }

            var response = Answer(request);
            if (!fault)
            {
                return Task.FromResult(response);
            }

            Faults++;
            switch (random.Next(6))
            {
                case 0:
                    throw new HttpRequestException("The connection was reset.", new IOException());
                case 1:
                    throw new TaskCanceledException("The request timed out.", new TimeoutException());
                case 2:
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                case 3:
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(random.Next(200))) } });
                case 4:
                    return Task.FromResult(new HttpResponseMessage(response.StatusCode) { Content = new StringContent("<html><body>Please sign in to this network</body></html>") });
                default:
                    // The start of the right answer, with some of it damaged.
                    var bytes = response.Content.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
                    bytes = bytes[..random.Next((bytes.Length / 2) + 1, bytes.Length + 1)];
                    for (var i = 0; i < 20; i++)
                    {
                        bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                    }

                    return Task.FromResult(new HttpResponseMessage(response.StatusCode) { Content = new ByteArrayContent(bytes) });
            }
        }
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("metars.cache.csv.gz", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(MetarFile()) { Headers = { LastModified = clock.GetUtcNow() } } };
        }

        if (path.EndsWith("sigmets.cache.json.gz", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Compress(recording.SigmetFile)) { Headers = { LastModified = clock.GetUtcNow() } } };
        }

        if (ModelPath().Match(path) is not { Success: true } match)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not found") };
        }

        var cycle = DateTimeOffset.ParseExact(match.Groups[1].Value + match.Groups[2].Value, "yyyyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        if (cycle + Recording.ModelDelay > clock.GetUtcNow() || !models.TryGetValue((cycle, int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)), out var file))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not found") };
        }

        if (match.Groups[4].Success)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(file.Index) };
        }

        var range = request.Headers.Range!.Ranges.Single();
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(file.Bytes[(int)range.From!.Value..((int)range.To!.Value + 1)]) };
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(bytes);
        }

        return output.ToArray();
    }

    /// <summary>The latest report of each station, as the real file has.</summary>
    private byte[] MetarFile()
    {
        var now = clock.GetUtcNow();
        var latest = new Dictionary<string, (DateTimeOffset Observed, string Line)>();
        foreach (var (received, report, line) in recording.Metars.TakeWhile(m => m.Received <= now))
        {
            if (!latest.TryGetValue(report.Metar.StationId, out var old) || old.Observed <= report.ObservedUtc)
            {
                latest[report.Metar.StationId] = (report.ObservedUtc, line);
            }
        }

        using var output = new MemoryStream();
        using (var writer = new StreamWriter(new GZipStream(output, CompressionLevel.Fastest)))
        {
            writer.WriteLine(Recording.MetarHeader);
            foreach (var (_, line) in latest.Values)
            {
                writer.WriteLine(line);
            }
        }

        return output.ToArray();
    }

    /// <summary>Works out the .idx file that goes with a GRIB file.</summary>
    private static ((DateTimeOffset, int) Key, byte[] Bytes, string Index) Describe(byte[] bytes)
    {
        var index = new StringBuilder();
        var (offset, number) = (0, 1);
        GribMessage? first = null;
        while (offset < bytes.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(offset + 8));
            var message = GribDecoder.DecodeAll(bytes.AsSpan(offset, length))[0];
            first ??= message;
            var variable = message.Variable switch
            {
                GribVariable.TemperatureK => "TMP",
                GribVariable.RelativeHumidityPercent => "RH",
                GribVariable.WindUMps => "UGRD",
                GribVariable.WindVMps => "VGRD",
                GribVariable.SeaLevelPressurePa => "PRMSL",
                GribVariable.HeightM => "HGT",
                GribVariable.CloudCoverPercent => "TCDC",
                _ => "OTHER",
            };
            var level = message.Surface switch
            {
                GribSurface.Pressure => $"{message.Level / 100:F0} mb",
                GribSurface.AboveGround => $"{message.Level:F0} m above ground",
                GribSurface.SeaLevel => "mean sea level",
                _ => "other",
            };
            index.Append(CultureInfo.InvariantCulture, $"{number++}:{offset}:d={message.CycleUtc:yyyyMMddHH}:{variable}:{level}:fcst:\n");
            offset += length;
        }

        // The last record of an index has no end, and we always need the last one here.
        index.Append(CultureInfo.InvariantCulture, $"{number}:{offset}:d=0:END:none:fcst:\n");
        return ((first!.CycleUtc, (int)(first.ValidUtc - first.CycleUtc).TotalHours), bytes, index.ToString());
    }

    [GeneratedRegex(@"gfs\.(\d{8})/(\d\d)/atmos/gfs\.t\d\dz\.pgrb2\.1p00\.f(\d{3})(\.idx)?$")]
    private static partial Regex ModelPath();
}
