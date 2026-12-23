using System.Net;
using System.Net.Http.Headers;
using Wx.Sources;

namespace Wx.Tests;

public sealed class DownloadTests : IDisposable
{
    private static readonly Uri Url = new("https://example.test/data/metars.cache.csv.gz");
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private readonly string directory = Directory.CreateTempSubdirectory("wx-tests-").FullName;
    private readonly TestClock clock = new();
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> replies = new();
    private readonly List<HttpRequestMessage> requests = [];

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public async Task AsksAgainOnlyAfterTheIntervalAndOnlyForChanges()
    {
        Reply("one");
        Assert.Equal("one", (await GetAsync()).Value);
        Assert.Equal("one", (await GetAsync()).Value); // a new downloader, as after a restart
        Assert.Single(requests);

        clock.Advance(Interval);
        replies.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        Assert.Equal("one", (await GetAsync()).Value);
        Assert.Equal("\"tag-one\"", requests[1].Headers.IfNoneMatch.ToString());
        Assert.NotNull(requests[1].Headers.IfModifiedSince);

        Assert.Equal("one", (await GetAsync()).Value); // the 304 restarts the interval
        Assert.Equal(2, requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "bad")]
    [InlineData(HttpStatusCode.NotFound, "gone")]
    public async Task KeepsTheLastGoodDataWhenTheNewIsUnusable(HttpStatusCode status, string content)
    {
        Reply("one");
        var first = await GetAsync();
        clock.Advance(Interval);
        Reply(content, status);

        var second = await GetAsync();

        Assert.Equal("one", second.Value);
        Assert.Equal(first.Entry, second.Entry); // so its age stays honest
        Assert.NotNull(second.Error);
        clock.Advance(Interval);
        Reply("two");
        Assert.Equal("two", (await GetAsync()).Value);
    }

    [Fact]
    public async Task WaitsAsLongAsTheServerAsksEvenInLaterCalls()
    {
        var downloader = Downloader();
        replies.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(10)) } });
        await Assert.ThrowsAsync<SourceUnavailableException>(() => Get(downloader));
        clock.Advance(TimeSpan.FromMinutes(9));
        await Assert.ThrowsAsync<SourceUnavailableException>(() => Get(downloader));
        Assert.Single(requests);

        clock.Advance(TimeSpan.FromMinutes(1));
        Reply("one");
        Assert.Equal("one", (await Get(downloader)).Value);
    }

    [Fact]
    public async Task ALockedDiskDoesNotCostUsTheData()
    {
        Reply("one");
        await GetAsync();
        clock.Advance(Interval);
        Reply("two");
        var downloader = Downloader();
        using (var hold = new FileStream(Directory.GetFiles(directory, "*.gz").Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var download = await Get(downloader);
            Assert.Equal(("two", null), (download.Value, download.Error));
        }

        Assert.Equal("two", (await Get(downloader)).Value); // Remembered, so not asked for again.
        Assert.Equal(2, requests.Count);
    }

    private static Task<Download<string>> Get(CachedDownloader downloader) =>
        downloader.GetAsync(Url, Interval, System.Text.Encoding.UTF8.GetString);

    [Fact]
    public async Task RetriesWithGrowingDelays()
    {
        Reply("busy", HttpStatusCode.ServiceUnavailable);
        replies.Enqueue(_ => throw new HttpRequestException("network down"));
        Reply("one");

        Assert.Equal("one", (await GetAsync()).Value);
        Assert.Equal(2, clock.Delays.Count);
        Assert.InRange(clock.Delays[0].TotalSeconds, 1, 2);
        Assert.InRange(clock.Delays[1].TotalSeconds, 2, 4);
    }

    [Fact]
    public async Task FailsClearlyWithNoDataAtAll()
    {
        for (var i = 0; i < 4; i++)
        {
            replies.Enqueue(_ => throw new HttpRequestException("network down"));
        }

        await Assert.ThrowsAsync<SourceUnavailableException>(GetAsync);
        Assert.Equal(4, requests.Count);
    }

    [Fact]
    public async Task IgnoresADamagedCache()
    {
        Reply("one");
        await GetAsync();
        File.WriteAllText(Path.Combine(directory, "metars.cache.csv.gz"), "bad");
        Reply("two");

        Assert.Equal("two", (await GetAsync()).Value);
        Assert.Empty(requests[1].Headers.IfNoneMatch); // or the server might answer "not modified"
    }

    [Fact]
    public async Task RefusesATruncatedMetarFile()
    {
        var bytes = await File.ReadAllBytesAsync(MetarTests.CapturedPath);
        replies.Enqueue(_ => new HttpResponseMessage { Content = new ByteArrayContent(bytes[..(bytes.Length / 2)]) });
        replies.Enqueue(_ => new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
        var options = new SourceOptions { MetarUrl = Url, CacheDirectory = directory };
        var source = new MetarSource(Downloader(), options);

        await Assert.ThrowsAsync<SourceUnavailableException>(() => source.GetAsync());
        Assert.Equal(5128, (await source.GetAsync()).Value.RowCount);
    }

    [Fact]
    [Trait("Category", "Live")]
    public async Task LiveMetarsParse()
    {
        using var http = RetryingHttp.CreateClient();
        var options = new SourceOptions { CacheDirectory = directory };
        var download = await new MetarSource(new CachedDownloader(new RetryingHttp(http, TimeProvider.System, Random.Shared), directory, TimeProvider.System), options).GetAsync();

        Assert.Null(download.Error);
        Assert.InRange(download.Value.Problems.Count, 0, download.Value.RowCount / 100);
        Assert.InRange(DateTimeOffset.UtcNow - download.Entry.ModifiedUtc!.Value, TimeSpan.FromMinutes(-5), TimeSpan.FromMinutes(30));
    }

    [Fact]
    [Trait("Category", "Live")]
    public async Task LiveStationsParse()
    {
        using var http = RetryingHttp.CreateClient();
        var options = new SourceOptions { CacheDirectory = directory };
        var download = await new StationSource(new CachedDownloader(new RetryingHttp(http, TimeProvider.System, Random.Shared), directory, TimeProvider.System), options).GetAsync();

        Assert.Null(download.Error);
        Assert.All(download.Value, s => Assert.InRange(s.ElevationM, -430, 4500));
        Assert.InRange(download.Value.Single(s => s.Id == "EGLL").ElevationM, 20, 30);
    }

    private Task<Download<string>> GetAsync() => Downloader().GetAsync(Url, Interval, bytes =>
        System.Text.Encoding.UTF8.GetString(bytes) is var text && text == "bad" ? throw new FormatException("unusable") : text);

    private CachedDownloader Downloader() => new(new RetryingHttp(new HttpClient(new Handler(this)), clock, new Random(1)), directory, clock);

    private void Reply(string content, HttpStatusCode status = HttpStatusCode.OK) => replies.Enqueue(_ =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(content) };
        response.Headers.ETag = new EntityTagHeaderValue($"\"tag-{content}\"");
        response.Content.Headers.LastModified = clock.GetUtcNow();
        return response;
    });

    private sealed class Handler(DownloadTests test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            test.requests.Add(request);
            return Task.FromResult(test.replies.Dequeue()(request));
        }
    }

    /// <summary>Stands still until told otherwise. Delays finish at once and are recorded.</summary>
    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 23, 20, 45, 0, TimeSpan.Zero);

        public List<TimeSpan> Delays { get; } = [];

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan time) => now += time;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
