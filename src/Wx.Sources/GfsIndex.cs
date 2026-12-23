using System.Globalization;

namespace Wx.Sources;

/// <param name="Length">Null for the last record, which runs to the end of the file.</param>
public sealed record GfsRecord(long Offset, long? Length, string Variable, string Level);

/// <summary>Reads the .idx file that lists where each record of a GFS file starts.</summary>
public static class GfsIndex
{
    /// <exception cref="FormatException">This is not an index file.</exception>
    public static IReadOnlyList<GfsRecord> Parse(string text)
    {
        // 583:34759352:d=2026122312:DPT:2 m above ground:6 hour fcst:
        var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => line.Split(':')).ToArray();
        if (rows.Length == 0 || rows.Any(r => r.Length < 6))
        {
            throw new FormatException("The GFS index is not in the expected form.");
        }

        var offsets = rows.Select(r => long.Parse(r[1], CultureInfo.InvariantCulture)).ToArray();
        return [.. rows.Select((r, i) => new GfsRecord(offsets[i], i + 1 < rows.Length ? offsets[i + 1] - offsets[i] : null, r[3], r[4]))];
    }

    /// <summary>Picks the records we decode, in file order.</summary>
    /// <exception cref="FormatException">One is not listed, as happens while a file is still being written.</exception>
    public static IReadOnlyList<GfsRecord> Select(IReadOnlyList<GfsRecord> records, IReadOnlyList<int> levelsHpa)
    {
        string[] aloft = ["HGT", "TMP", "RH", "TCDC", "UGRD", "VGRD"];
        var wanted = aloft.SelectMany(v => levelsHpa.Select(hpa => (Variable: v, Level: $"{hpa} mb")))
            .Append(("PRMSL", "mean sea level"))
            .Append(("UGRD", "10 m above ground"))
            .Append(("VGRD", "10 m above ground"))
            .ToHashSet();
        var found = records.Where(r => wanted.Contains((r.Variable, r.Level))).ToArray();
        return found.Length == wanted.Count && found.All(r => r.Length > 0)
            ? found
            : throw new FormatException($"The GFS index lists {found.Length} of the {wanted.Count} records we need.");
    }

    /// <summary>Joins neighbouring records into byte ranges.</summary>
    public static IReadOnlyList<IReadOnlyList<GfsRecord>> Group(IReadOnlyList<GfsRecord> records, long largestGapBytes)
    {
        var groups = new List<List<GfsRecord>>();
        long end = 0;
        foreach (var record in records)
        {
            if (groups.Count == 0 || record.Offset - end > largestGapBytes)
            {
                groups.Add([]);
            }

            groups[^1].Add(record);
            end = record.Offset + record.Length!.Value;
        }

        return groups;
    }
}
