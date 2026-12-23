using System.Net;
using System.Text;
using Wx.Core;
using Wx.Sources;

namespace Wx.Tests;

public sealed class GfsSourceTests : IDisposable
{
    private static readonly GfsServer Second = new(new Uri("https://two.test/"), Parallel: 1, PauseSeconds: 10, LargestGapBytes: 1_000_000);

    private readonly string directory = Directory.CreateTempSubdirectory("wx-tests-").FullName;
    private readonly TestClock clock = new() { Now = new(2026, 12, 23, 22, 30, 0, TimeSpan.Zero) };
    private readonly Dictionary<string, byte[]> files = [];
    private readonly List<string> requests = [];
    private bool ignoreRanges;

    public GfsSourceTests()
    {
        Publish("12/atmos/gfs.t12z.pgrb2.1p00.f009", GribTests.Sample009);
        Publish("12/atmos/gfs.t12z.pgrb2.1p00.f012", GribTests.Sample012);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void FindsEveryRecordInARealIndex()
    {
        var records = GfsIndex.Parse(File.ReadAllText(GribTests.PathOf("gfs-2026122312-f009.idx")));
        var chosen = GfsIndex.Select(records, new SourceOptions().GfsLevelsHpa);

        Assert.Equal(743, records.Count);
        Assert.Equal((21 * 5) + 3, chosen.Count);
        Assert.InRange(chosen.Sum(r => r.Length!.Value), 7_000_000, 8_000_000);
        Assert.InRange(GfsIndex.Group(chosen, 0).Count, 20, 60);
        Assert.InRange(GfsIndex.Group(chosen, 1_000_000).Count, 1, 5);
        Assert.Throws<FormatException>(() => GfsIndex.Select([.. records.Take(400)], new SourceOptions().GfsLevelsHpa));
        Assert.Throws<FormatException>(() => GfsIndex.Parse("<html>"));
    }

    [Fact]
    public async Task UsesTheNewestCompleteRunAndCachesIt()
    {
        var first = await Source().GetAsync();

        Assert.Null(first.Error);
        Assert.Equal((21, 0), (first.Model.Earlier.ValidUtc.Hour, first.Model.Later.ValidUtc.Hour));
        Assert.Contains(requests, r => r.Contains("t18z", StringComparison.Ordinal)); // tried first, not there yet
        Assert.Equal(2, Directory.GetFiles(directory).Length);

        requests.Clear();
        var second = await Source().GetAsync(); // as after a restart
        Assert.Equal(first.Model.Later.CycleUtc, second.Model.Later.CycleUtc);
        Assert.All(requests, r => Assert.Contains("t18z", r, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FallsBackToTheSecondServer()
    {
        foreach (var name in files.Keys.Where(k => k.StartsWith("one", StringComparison.Ordinal)).ToArray())
        {
            files[name] = "broken"u8.ToArray();
        }

        var download = await Source().GetAsync();
        Assert.Null(download.Error);
        Assert.Contains(requests, r => r.StartsWith("two", StringComparison.Ordinal));
    }

    /// <summary>NOMADS answers 403 for a run that is not published yet.</summary>
    [Fact]
    public async Task UnderstandsNomadsWhenItIsTheOnlyServer()
    {
        var download = await Source(onlySecond: true).GetAsync();
        Assert.Null(download.Error);
        Assert.Equal(12, download.Model.Later.CycleUtc.Hour);
    }

    [Fact]
    public async Task KeepsOldDataWhenTheServersAreDown()
    {
        await Source().GetAsync();
        files.Clear();
        clock.Now = clock.Now.AddHours(7);

        var download = await Source().GetAsync();
        Assert.Equal(0, download.Model.Later.ValidUtc.Hour);
        Assert.NotNull(download.Error);

        Directory.Delete(directory, recursive: true);
        await Assert.ThrowsAsync<SourceUnavailableException>(() => Source().GetAsync());
        Directory.CreateDirectory(directory);
    }

    [Fact]
    public async Task RefusesAServerThatIgnoresRanges()
    {
        ignoreRanges = true;
        var exception = await Assert.ThrowsAsync<SourceUnavailableException>(() => Source().GetAsync());
        Assert.Contains("ignored the byte range", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Live")]
    public async Task LiveModelIsPlausible()
    {
        using var http = RetryingHttp.CreateClient();
        var options = new SourceOptions { CacheDirectory = directory };
        var download = await new GfsSource(new RetryingHttp(http, TimeProvider.System, Random.Shared), options, TimeProvider.System).GetAsync();

        Assert.Null(download.Error);
        var profile = download.Model.ProfileAt(GeoPoint.FromDegrees(29.5, -98.3), DateTimeOffset.UtcNow);
        Assert.Equal(21, profile.Levels.Count);
        Assert.InRange(profile.At(10_668).TemperatureK, 205, 245);
        Assert.InRange(profile.SeaLevelPressurePa, 95_000, 106_000);
    }

    private GfsSource Source(bool onlySecond = false) => new(
        new RetryingHttp(new HttpClient(new Handler(this)), clock, new Random(1)),
        new SourceOptions
        {
            CacheDirectory = directory,
            GfsLevelsHpa = [250],
            GfsServers = onlySecond ? [Second] : [new(new Uri("https://one.test/")), Second],
        },
        clock);

    /// <summary>Serves a sample with filler between its messages, and an index that says where each one is.</summary>
    private void Publish(string path, string sample)
    {
        var bytes = GribTests.Read(sample);
        string[] names = ["PRMSL:mean sea level", "HGT:250 mb", "TMP:250 mb", "RH:250 mb", "TCDC:250 mb", "UGRD:250 mb", "VGRD:250 mb", "UGRD:10 m above ground", "VGRD:10 m above ground"];
        using var file = new MemoryStream();
        var index = new StringBuilder();
        var position = 0;
        for (var i = 0; i < names.Length; i++)
        {
            var length = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(position + 8));
            index.Append($"{(2 * i) + 1}:{file.Position}:d=2026122312:{names[i]}:9 hour fcst:\n");
            file.Write(bytes, position, length);
            index.Append($"{(2 * i) + 2}:{file.Position}:d=2026122312:ABSV:250 mb:9 hour fcst:\n");
            file.Write(new byte[1000]);
            position += length;
        }

        foreach (var host in (string[])["one", "two"])
        {
            files[$"{host}.test/gfs.20261223/{path}"] = file.ToArray();
            files[$"{host}.test/gfs.20261223/{path}.idx"] = Encoding.ASCII.GetBytes(index.ToString());
        }
    }

    private sealed class Handler(GfsSourceTests test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = request.RequestUri!.Host + request.RequestUri.AbsolutePath;
            lock (test.requests)
            {
                test.requests.Add(name);
            }

            if (test.files.Count == 0)
            {
                throw new HttpRequestException("network down");
            }

            if (!test.files.TryGetValue(name, out var bytes))
            {
                return Task.FromResult(name.StartsWith("two", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<title>Request for Future Data</title>") }
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (request.Headers.Range?.Ranges.Single() is not { } range || test.ignoreRanges)
            {
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(bytes[(int)range.From!.Value..((int)range.To!.Value + 1)]),
            });
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
