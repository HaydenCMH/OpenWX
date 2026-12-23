using System.IO.Compression;
using Wx.Core;

namespace Wx.Tests;

public class MetarTests
{
    private const string Header = "raw_text,station_id,observation_time,latitude,longitude,elevation_m\n";

    [Fact]
    public void ParsesAFullReport()
    {
        var (metar, unrecognised) = MetarParser.Parse(
            "SPECI KCMH 232043Z 14014G23KT 100V180 2 1/2SM R28L/2600FT -RA BR FEW009 BKN019 OVC037CB 14/M03 A2956 RMK AO2 P0004 JUNK");

        Assert.Empty(unrecognised);
        Assert.Equal("KCMH", metar.StationId);
        Assert.Equal(140, Degrees(metar.Wind!.FromRad), 0.001);
        Assert.Equal(7.2022, metar.Wind.SpeedMps, 0.001); // 14 kt
        Assert.Equal(11.8322, metar.Wind.GustMps!.Value, 0.001); // 23 kt
        Assert.Equal((100, 180), ((int)Math.Round(Degrees(metar.Wind.VariableFromRad)), (int)Math.Round(Degrees(metar.Wind.VariableToRad))));
        Assert.Equal(new MetarVisibility(4023.36, false), metar.Visibility); // 2.5 statute miles
        Assert.Equal(["-RA", "BR"], metar.Weather);
        Assert.Equal([2, 6, 8], metar.Clouds!.Select(c => c.Oktas));
        Assert.Equal(274.32, metar.Clouds![0].BaseM!.Value, 0.001); // 900 ft
        Assert.Equal(ConvectiveCloud.Cumulonimbus, metar.Clouds[2].Convective);
        Assert.Equal(287.15, metar.TemperatureK);
        Assert.Equal(270.15, metar.DewPointK);
        Assert.Equal(100_102, metar.PressurePa!.Value, 1.0); // 29.56 inHg = 1001.02 hPa
    }

    [Theory]
    [InlineData("9999", 10_000, true)]
    [InlineData("0350", 350, false)]
    [InlineData("M0050", 50, false)]
    [InlineData("10SM", 16_093.44, true)]
    [InlineData("P6SM", 9656.064, true)]
    [InlineData("M1/4SM", 402.336, false)]
    [InlineData("17KM", 17_000, false)]
    public void ParsesVisibility(string group, double distanceM, bool isAtLeast)
    {
        var visibility = Parse(group).Visibility!;

        Assert.Equal(distanceM, visibility.DistanceM, 0.001);
        Assert.Equal(isAtLeast, visibility.IsAtLeast);
    }

    [Fact]
    public void MissingIsNotZeroOrClear()
    {
        var missing = Parse("/////KT //// // ////// ///// Q////");
        Assert.Equal(new Metar("XXXX"), missing with { Weather = [] });

        Assert.Empty(Parse("CAVOK").Clouds!);
        Assert.Empty(Parse("CLR").Clouds!);
        Assert.Null(Assert.Single(Parse("BKN///").Clouds!).BaseM);
        Assert.Null(Parse("17/").DewPointK);
        Assert.Null(Parse("VRB03KT").Wind!.FromRad);
        Assert.Equal(5, Parse("18005MPS").Wind!.SpeedMps);
    }

    [Theory]
    [InlineData("99010KT")]
    [InlineData("1904G14KT")]
    [InlineData("Q9942")]
    [InlineData("SCT08")]
    public void ReportsBadGroups(string group) => Assert.Equal([group], MetarParser.Parse($"METAR XXXX 232000Z {group}").Unrecognised);

    [Fact]
    public void ReadsTheCsvByColumnName()
    {
        const string Rows = """
            "METAR AAAA 232000Z CLR",AAAA,2026-12-23T20:00:00.000Z,10.5,-20.25,9999
            METAR BBBB 232000Z CLR,BBBB,2026-12-23T20:00:00.000Z,null,,5
            too,short
            """;
        var snapshot = MetarCsvReader.Read(new StringReader(Header + Rows));

        Assert.Equal(3, snapshot.RowCount);
        var report = Assert.Single(snapshot.Reports);
        Assert.Null(report.ElevationM);
        Assert.Equal(-20.25, report.Position.LongitudeDeg, 0.0001);
        Assert.Single(snapshot.Problems);
        Assert.Throws<FormatException>(() => MetarCsvReader.Read(new StringReader("<html>\nsorry\n")));
    }

    /// <summary>The M1 exit check: 99% of a full captured file parses.</summary>
    [Fact]
    public void ParsesNinetyNinePercentOfTheCapturedFile()
    {
        var snapshot = Captured();

        Assert.Equal(5128, snapshot.RowCount);
        Assert.InRange(snapshot.Problems.Count, 0, snapshot.RowCount / 100);
        Assert.InRange(snapshot.Reports.Count, 5120, 5128);
    }

    /// <summary>aviationweather.gov decodes each report itself, which gives an independent answer to compare with.</summary>
    [Fact]
    public void AgreesWithTheServersOwnDecoding()
    {
        // These reports contradict themselves. We follow the report body; the server used a remark or a second pressure group.
        string[] contradictory = ["KHOE", "LBIA", "LIRP", "MZBZ", "OTBH"];

        using var reader = OpenCaptured();
        var header = reader.ReadLine()!.Split(',');
        var differences = new List<string>();
        var compared = 0;
        while (reader.ReadLine() is { } line)
        {
            var end = line.IndexOf("\",", StringComparison.Ordinal);
            var raw = line[1..end];
            var cells = line[(end + 2)..].Split(',').Prepend(raw).ToArray();
            var (metar, unrecognised) = MetarParser.Parse(raw);
            if (unrecognised.Count > 0 || contradictory.Contains(metar.StationId))
            {
                continue;
            }

            Compare("wind_dir_degrees", Degrees(metar.Wind?.FromRad), 0.5);
            Compare("wind_speed_kt", metar.Wind?.SpeedMps / Units.MpsPerKnot, 0.6);
            Compare("wind_gust_kt", metar.Wind?.GustMps / Units.MpsPerKnot, 0.6);
            Compare("temp_c", metar.TemperatureK - Units.ZeroCelsiusK, 0.6);
            Compare("dewpoint_c", metar.DewPointK - Units.ZeroCelsiusK, 0.6);
            Compare("altim_in_hg", metar.PressurePa / Units.PascalsPerInchHg, 0.011);
            Compare("visibility_statute_mi", metar.Visibility is { IsAtLeast: false } v ? v.DistanceM / Units.MetresPerStatuteMile : null, 0.02);

            void Compare(string column, double? ours, double tolerance)
            {
                if (ours is not { } value || double.IsNaN(value) || !double.TryParse(cells[Array.IndexOf(header, column)], out var theirs))
                {
                    return;
                }

                compared++;
                if (Math.Abs(value - theirs) > tolerance)
                {
                    differences.Add($"{column}: ours {value:F2}, theirs {theirs}: {raw}");
                }
            }
        }

        Assert.InRange(compared, 25_000, 40_000);
        Assert.True(differences.Count == 0, $"{differences.Count} of {compared}:\n{string.Join('\n', differences.Take(25))}");
    }

    /// <summary>The sim resets a station when it gets a bad string, so everything we send must be readable.</summary>
    [Fact]
    public void EveryCapturedReportBecomesAValidSimString()
    {
        var encoder = new ObservationEncoder();
        foreach (var report in Captured().Reports)
        {
            var observation = MetarConverter.Convert(report.Metar).Observation;
            var text = encoder.Encode(observation);
            var decoded = ObservationDecoder.Decode(text);

            Assert.True(decoded.Unrecognised.Count == 0, $"{text} from {report.RawText}");
            var differences = ObservationComparer.Compare(observation, decoded.Observation);
            Assert.True(differences.Count == 0, $"{string.Join("; ", differences)}: {text} from {report.RawText}");
        }
    }

    [Theory]
    [InlineData("METAR XXXX 232000Z 27010KT 9999 +TSRA FEW020CB BKN040 20/18 Q1000", "50KM 2CB020&CB000ANHR000N 6ST040&ST000RNVN000N 20/18")]
    [InlineData("METAR XXXX 232000Z 27010KT 2000 -SHSN VCTS SCT010 OVC030 M02/M04 Q1000", " 2000NDV 4CU010&CU000RNLS000N 8ST030&ST000RNLS000N -02/-04")]
    [InlineData("METAR XXXX 232000Z 27010KT 2000 PL BCFG UP OVC030 M02/M04 Q1000", " 2000NDV 8ST030&ST000RNMR000N ")]
    [InlineData("METAR XXXX 232000Z 27010KT 0100 FG VV002 02/02 Q1000", " 0100NDV 8ST002&ST000RNVN000N 02/02")]
    [InlineData("METAR XXXX 232000Z 27010KT 4SM BR -FZRA -SN OVC013 M00/M01 A2933", " 6437NDV 8ST013&ST000RNLR000N ")]
    [InlineData("METAR XXXX 232000Z 27010KT 9999 -SNRA BKN040 01/00 Q1000", "6ST040&ST000RNLS000N")]
    // As measured at KMIE: P3D draws rain only if the lowest layer has it.
    [InlineData("SPECI KMIE 232240Z 00000KT 2SM +RA BR FEW022 BKN042 OVC055 12/12 A2941", " 2CU022&CU000RNHR000N 6ST042&ST000RNHR000N 8ST055&ST000RNHR000N ")]
    [InlineData("METAR XXXX 232000Z 27010KT 9999 RA BKN020 OVC040 SCT250 10/09 Q1000", "4CI250&CI000RNVN000N")]
    [InlineData("METAR XXXX 232000Z 27010KT 9999 UP BKN040 01/00 Q1000", "6ST040&ST000RNMR000N")]
    [InlineData("METAR XXXX 232000Z 27010KT 9999 TS BKN040 20/10 Q1000", "6CB040&CB000ANVN000N")]
    [InlineData("METAR XXXX 232000Z 27010KT CAVOK 02/ Q1000", " 50KM CLR 02/-08 ")]
    [InlineData("METAR XXXX 232000Z 27010KT 9999 // ////// 07/06", "XXXX 000000Z 27010KT 50KM 07/06")]
    public void ConvertsToSimStrings(string raw, string expected) =>
        Assert.Contains(expected, new ObservationEncoder().Encode(MetarConverter.Convert(MetarParser.Parse(raw).Metar).Observation), StringComparison.Ordinal);

    [Fact]
    public void DistanceMatchesAKnownRoute() =>
        // LHR to JFK, great circle: 5,540 km (Great Circle Mapper; ours assumes a sphere).
        Assert.Equal(5_540_000, GeoPoint.FromDegrees(51.4775, -0.4614).DistanceM(GeoPoint.FromDegrees(40.6398, -73.7789)), 20_000.0);

    internal static StreamReader OpenCaptured() =>
        new(new GZipStream(File.OpenRead(CapturedPath), CompressionMode.Decompress));

    internal static string CapturedPath { get; } = Path.Combine(AppContext.BaseDirectory, "fixtures", "metars-20261223T2045Z.csv.gz");

    internal static MetarSnapshot Captured()
    {
        using var reader = OpenCaptured();
        return MetarCsvReader.Read(reader);
    }

    private static Metar Parse(string groups) => MetarParser.Parse($"METAR XXXX 232000Z {groups}").Metar;

    private static double Degrees(double? radians) => radians is { } value ? Units.RadiansToDegrees(value) : double.NaN;
}
