using System.Globalization;
using System.Text;

namespace Wx.Core;

/// <summary>Reads aviationweather.gov's METAR cache file, once decompressed.</summary>
public static class MetarCsvReader
{
    // The source writes this when it does not know a station's elevation.
    private const double UnknownElevationM = 9999;

    /// <exception cref="FormatException">The text is not a METAR cache file.</exception>
    public static MetarSnapshot Read(TextReader reader)
    {
        var header = ReadRow(reader) ?? throw new FormatException("The METAR file is empty.");
        var rawText = Column("raw_text");
        var time = Column("observation_time");
        var latitude = Column("latitude");
        var longitude = Column("longitude");
        var elevation = Column("elevation_m");

        var reports = new List<SurfaceReport>();
        var problems = new List<MetarProblem>();
        var rowCount = 0;
        while (ReadRow(reader) is { } row)
        {
            rowCount++;
            if (row.Count != header.Count)
            {
                problems.Add(new MetarProblem(string.Join(',', row), ["wrong number of columns"]));
                continue;
            }

            var (metar, unrecognised) = MetarParser.Parse(row[rawText]);
            if (unrecognised.Count > 0)
            {
                problems.Add(new MetarProblem(row[rawText], unrecognised));
            }

            if (Number(row[latitude]) is { } latitudeDeg
                && Number(row[longitude]) is { } longitudeDeg
                && DateTimeOffset.TryParse(row[time], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var observedUtc))
            {
                var elevationM = Number(row[elevation]);
                reports.Add(new SurfaceReport(
                    metar,
                    GeoPoint.FromDegrees(latitudeDeg, longitudeDeg),
                    elevationM == UnknownElevationM ? null : elevationM,
                    observedUtc,
                    row[rawText]));
            }
        }

        return new MetarSnapshot(reports, problems, rowCount);

        // Some names repeat (sky_cover), so take the first.
        int Column(string name) => header.IndexOf(name) is >= 0 and var index ? index : throw new FormatException($"The METAR file has no '{name}' column.");
    }

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Reads one record, allowing quoted fields with commas, doubled quotes and line breaks.</summary>
    private static List<string>? ReadRow(TextReader reader)
    {
        if (reader.Peek() < 0)
        {
            return null;
        }

        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        while (true)
        {
            var next = reader.Read();
            if (quoted && next >= 0)
            {
                if (next != '"')
                {
                    field.Append((char)next);
                }
                else if (reader.Peek() == '"')
                {
                    field.Append((char)reader.Read());
                }
                else
                {
                    quoted = false;
                }
            }
            else if (next == '"')
            {
                quoted = true;
            }
            else if (next == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (next is '\n' or < 0)
            {
                row.Add(field.ToString());
                return row;
            }
            else if (next != '\r')
            {
                field.Append((char)next);
            }
        }
    }
}
