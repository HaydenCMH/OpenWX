using System.Globalization;
using Wx.Core;

namespace Wx.Tests;

public class GribTests
{
    internal const string Sample009 = "gfs-2026122312-f009-sample.grib2";
    internal const string Sample012 = "gfs-2026122312-f012-sample.grib2";
    private static readonly GeoPoint Randolph = GeoPoint.FromDegrees(29.5155, -98.2804);

    /// <summary>
    /// Reference values come from ecCodes 2.51.0. The samples are real GFS messages (template 5.3);
    /// "repacked" is one of them re-encoded by ecCodes in templates 5.0 and 5.2.
    /// </summary>
    [Theory]
    [InlineData(Sample009, 9)]
    [InlineData(Sample012, 9)]
    [InlineData("repacked-by-eccodes.grib2", 2)]
    public void MatchesEcCodes(string file, int messageCount)
    {
        var messages = GribDecoder.DecodeAll(Read(file));
        Assert.Equal(messageCount, messages.Count);

        var rows = File.ReadLines(PathOf("reference-eccodes.csv")).Skip(1).Select(l => l.Split(',')).Where(r => r[0] == file).ToArray();
        Assert.Equal(messageCount * 45, rows.Length);
        foreach (var row in rows)
        {
            var message = messages[int.Parse(row[1], CultureInfo.InvariantCulture)];
            var (index, tolerance) = (int.Parse(row[9], CultureInfo.InvariantCulture), Math.Abs(Number(row[12])) * 1e-6);
            Assert.Equal(row[2], message.Variable switch
            {
                GribVariable.SeaLevelPressurePa => "prmsl",
                GribVariable.HeightM => "gh",
                GribVariable.TemperatureK => "t",
                GribVariable.RelativeHumidityPercent => "r",
                GribVariable.CloudCoverPercent => "tcc",
                GribVariable.WindUMps => message.Surface == GribSurface.AboveGround ? "10u" : "u",
                GribVariable.WindVMps => message.Surface == GribSurface.AboveGround ? "10v" : "v",
                _ => "unknown",
            });
            Assert.Equal(row[4], message.ValidUtc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture));
            Assert.Equal(Number(row[12]), message.Values[index], tolerance + 1e-5);
            Assert.Equal(Number(row[6]), message.Values.Average(v => (double)v), Math.Abs(Number(row[6]) * 1e-6) + 1e-5);
            Assert.Equal(Number(row[10]), message.Grid.NorthDeg - (index / message.Grid.Columns * message.Grid.RowStepDeg), 1e-6);
            Assert.Equal(Number(row[11]), message.Grid.WestDeg + (index % message.Grid.Columns * message.Grid.ColumnStepDeg), 1e-6);
        }
    }

    [Fact]
    public void RefusesDamagedOrUnknownData()
    {
        var bytes = Read(Sample009);
        Assert.Throws<FormatException>(() => GribDecoder.DecodeAll(bytes.AsSpan(..^10)));
        Assert.Throws<FormatException>(() => GribDecoder.DecodeAll("<html>not grib</html>"u8));

        // Section 5 of the first message: 16 + 21 + 72 + 34 octets in; its template number is octets 10-11.
        Assert.Equal(5, bytes[16 + 21 + 72 + 34 + 4]);
        bytes[16 + 21 + 72 + 34 + 10] = 40;
        Assert.Contains("5.40", Assert.Throws<FormatException>(() => GribDecoder.DecodeAll(bytes)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InterpolatesBetweenGridPointsAndHours()
    {
        var early = State(Sample009);
        var late = State(Sample012);
        var model = new ModelAtmosphere(early, late);

        // On a grid point the profile is the reference value itself.
        var row = File.ReadLines(PathOf("reference-eccodes.csv")).Select(l => l.Split(',')).First(r => r[0] == Sample009 && r[2] == "u" && r[9] == "21154");
        var exact = early.ProfileAt(GeoPoint.FromDegrees(Number(row[10]), Number(row[11]) - 360));
        Assert.Equal(Number(row[12]), exact.Levels[0].Wind.UMps, 1e-3);

        var (a, b) = (early.ProfileAt(Randolph).Levels[0], late.ProfileAt(Randolph).Levels[0]);
        var third = model.ProfileAt(Randolph, early.ValidUtc.AddHours(1)).Levels[0];
        Assert.Equal((2 * a.Wind.UMps / 3) + (b.Wind.UMps / 3), third.Wind.UMps, 1e-9);
        Assert.Equal(b, model.ProfileAt(Randolph, late.ValidUtc.AddHours(5)).Levels[0]);
    }

    [Theory]
    [InlineData(90, 0)]
    [InlineData(-90, 180)]
    [InlineData(10, -180)]
    [InlineData(10, 180)]
    public void HandlesTheEdgesOfTheGrid(double latitudeDeg, double longitudeDeg)
    {
        var state = State(Sample009);
        var here = state.ProfileAt(GeoPoint.FromDegrees(latitudeDeg, longitudeDeg)).Levels[0];
        var near = state.ProfileAt(GeoPoint.FromDegrees(latitudeDeg * 0.99999, longitudeDeg - 0.0001)).Levels[0];

        Assert.Equal(here.AltitudeM, near.AltitudeM, 0.1);
        Assert.Equal(here.TemperatureK, near.TemperatureK, 0.01);

        // Across Greenwich, where the last column meets the first.
        var west = state.ProfileAt(GeoPoint.FromDegrees(latitudeDeg, -0.0001)).Levels[0];
        var east = state.ProfileAt(GeoPoint.FromDegrees(latitudeDeg, 0.0001)).Levels[0];
        Assert.Equal(west.AltitudeM, east.AltitudeM, 0.1);
    }

    /// <summary>The replay fixtures are cut out of the same GFS files, so both must give the same air.</summary>
    [Theory]
    [InlineData("short", 32.9, -97.0)]
    [InlineData("short", 26, -102)]
    [InlineData("short", 48, -80)]
    [InlineData("ocean", 51.5, -0.46)]
    [InlineData("ocean", 51.5, 0.46)]
    [InlineData("ocean", 40.6, -73.8)]
    public void ReadsAPartOfTheWorld(string track, double latitudeDeg, double longitudeDeg)
    {
        var part = new ModelState(GribDecoder.DecodeAll(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "replay", $"{track}-gfs-2026122312-f009.grib2"))), [250]);
        var point = GeoPoint.FromDegrees(latitudeDeg, longitudeDeg);
        var (here, world) = (part.ProfileAt(point).Levels[0], State(Sample009).ProfileAt(point).Levels[0]);

        Assert.Equal(world.AltitudeM, here.AltitudeM, 1.0);
        Assert.Equal(world.Wind.UMps, here.Wind.UMps, 0.1);
        Assert.Equal(world.Wind.VMps, here.Wind.VMps, 0.1);
        Assert.Equal(world.TemperatureK, here.TemperatureK, 0.05);
        Assert.Equal(world.CloudCover, here.CloudCover, 0.002);
    }

    [Theory]
    [InlineData(20, 0.5, 9.3)] // Common table values, e.g. 20 C at 50% gives 9.3 C.
    [InlineData(30, 0.8, 26.2)]
    [InlineData(15, 1, 15)]
    public void DewPointMatchesTables(double celsius, double humidity, double dewPointCelsius) =>
        Assert.Equal(dewPointCelsius, Humidity.DewPointK(celsius + 273.15, humidity) - 273.15, 0.1);

    internal static ModelState State(string file) => new(GribDecoder.DecodeAll(Read(file)), [250]);

    internal static byte[] Read(string file) => File.ReadAllBytes(PathOf(file));

    internal static string PathOf(string file) => Path.Combine(AppContext.BaseDirectory, "fixtures", "gfs", file);

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
