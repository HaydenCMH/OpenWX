namespace Wx.Core;

/// <param name="FromRad">Null when the direction is variable or missing.</param>
public sealed record MetarWind(
    double? FromRad,
    double SpeedMps,
    double? GustMps = null,
    double? VariableFromRad = null,
    double? VariableToRad = null);

/// <param name="IsAtLeast">The true value may be higher, as in 10SM, 9999 and CAVOK.</param>
public sealed record MetarVisibility(double DistanceM, bool IsAtLeast);

public enum ConvectiveCloud { None, ToweringCumulus, Cumulonimbus }

/// <param name="BaseM">Above the station. Null when the station could not measure it.</param>
public sealed record MetarCloud(int Oktas, double? BaseM, ConvectiveCloud Convective = ConvectiveCloud.None);

/// <summary>The body of one METAR, in SI units. Null means "not reported", never zero or clear.</summary>
public sealed record Metar(string StationId)
{
    public MetarWind? Wind { get; init; }

    public MetarVisibility? Visibility { get; init; }

    /// <summary>Present-weather groups as reported, such as "-RA" or "VCTS".</summary>
    public IReadOnlyList<string> Weather { get; init; } = [];

    /// <summary>Empty means the sky was reported clear.</summary>
    public IReadOnlyList<MetarCloud>? Clouds { get; init; }

    /// <summary>How far up one can see when the sky is hidden, as in VV002.</summary>
    public double? VerticalVisibilityM { get; init; }

    public double? TemperatureK { get; init; }

    public double? DewPointK { get; init; }

    public double? PressurePa { get; init; }
}

/// <param name="ElevationM">Null when the source does not know it.</param>
public sealed record SurfaceReport(Metar Metar, GeoPoint Position, double? ElevationM, DateTimeOffset ObservedUtc, string RawText);

/// <param name="Groups">The groups that were not understood. The rest of the report is still usable.</param>
public sealed record MetarProblem(string RawText, IReadOnlyList<string> Groups);

/// <param name="RowCount">All data rows, including those left out for lack of a position or time.</param>
public sealed record MetarSnapshot(IReadOnlyList<SurfaceReport> Reports, IReadOnlyList<MetarProblem> Problems, int RowCount);
