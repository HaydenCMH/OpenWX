namespace Wx.Core;

// Enum values are the letters P3D uses in its weather strings.
public enum Turbulence { None = 'N', Light = 'L', Moderate = 'M', Heavy = 'H', Severe = 'S' }

public enum WindShear { Gradual = 'G', Moderate = 'M', Steep = 'S', Instantaneous = 'I' }

public enum CloudTop { Flat = 'F', Round = 'R', Anvil = 'A' }

public enum PrecipitationRate { VeryLight = 'V', Light = 'L', Moderate = 'M', Heavy = 'H', Dense = 'D' }

/// <summary>P3D turns freezing rain into snow and hail into rain. Send rain below 0 C for freezing rain.</summary>
public enum PrecipitationType { None = 'N', Rain = 'R', FreezingRain = 'F', Hail = 'H', Snow = 'S' }

public enum Icing { None = 'N', Trace = 'T', Light = 'L', Moderate = 'M', Severe = 'S' }

/// <summary>The cloud types P3D draws natively.</summary>
public enum CloudType { CI, ST, CU, CB }

public sealed record SurfaceWind(
    WindVector Wind,
    double? GustMps = null,
    double? DepthM = null,
    Turbulence Turbulence = Turbulence.None,
    WindShear Shear = WindShear.Gradual,
    double? VariableFromRad = null,
    double? VariableToRad = null);

/// <summary>A winds-aloft group of the <c>&amp;A</c> form, which carries turbulence and shear.</summary>
/// <param name="AltitudeM">Above the station's elevation, not sea level.</param>
public sealed record TurbulentWindLayer(double AltitudeM, WindVector Wind, Turbulence Turbulence, WindShear Shear);

/// <summary>A winds-aloft group of the <c>@@@</c> form, which carries temperature.</summary>
/// <param name="TopAltitudeM">Above sea level.</param>
public sealed record AloftLayer(double TopAltitudeM, double TemperatureK, WindVector Wind);

public sealed record VisibilityLayer(double VisibilityM, double? BaseM = null, double? DepthM = null);

/// <param name="TopM">Counted like the base. The weather string has no place for it. Null leaves it to P3D.</param>
public sealed record CloudLayer(
    CloudType Type,
    int Oktas,
    double BaseM,
    CloudTop Top = CloudTop.Round,
    Turbulence Turbulence = Turbulence.None,
    PrecipitationRate PrecipitationRate = PrecipitationRate.VeryLight,
    PrecipitationType PrecipitationType = PrecipitationType.None,
    double PrecipitationBaseM = 0,
    Icing Icing = Icing.None,
    double? TopM = null);

/// <param name="AltitudeM">Above the station's elevation, not sea level.</param>
public sealed record TemperatureLayer(double TemperatureK, double DewPointK, double? AltitudeM = null);

/// <summary>Weather at one P3D station, in SI units. Null or empty means "not stated".</summary>
public sealed record SimObservation(string StationId)
{
    public SurfaceWind? SurfaceWind { get; init; }

    /// <summary>Use this or <see cref="Aloft"/>, never both.</summary>
    public IReadOnlyList<TurbulentWindLayer> TurbulentWinds { get; init; } = [];

    public IReadOnlyList<VisibilityLayer> Visibility { get; init; } = [];

    /// <summary>Present-weather groups. P3D works these out itself on read-back and ignores what we send.</summary>
    public IReadOnlyList<string> Conditions { get; init; } = [];

    public IReadOnlyList<CloudLayer> Clouds { get; init; } = [];

    /// <summary>States outright that there is no cloud, where an empty <see cref="Clouds"/> says nothing.</summary>
    public bool SkyClear { get; init; }

    public IReadOnlyList<TemperatureLayer> Temperatures { get; init; } = [];

    public double? PressurePa { get; init; }

    public IReadOnlyList<AloftLayer> Aloft { get; init; } = [];
}
