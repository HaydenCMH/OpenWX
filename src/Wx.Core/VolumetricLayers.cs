namespace Wx.Core;

/// <summary>
/// How to get volumetric clouds drawn. P3D draws each layer one change behind, and remembers it by its place in the
/// list, even through a clear sky, until something else takes that place. See "Volumetric clouds" in docs/sim-findings.md.
/// </summary>
public static class VolumetricLayers
{
    /// <summary>P3D may remember layers from before us, so this many places are always taken.</summary>
    public const int FewestPlaces = 4;

    /// <summary>What our add-on takes.</summary>
    public const int MostPlaces = 8;

    /// <summary>Above every aircraft and nearly every storm.</summary>
    public const double FillerBaseM = 60_000 * Units.MetresPerFoot;

    private const int Overcast = 8;
    private const double FillerDepthM = 500 * Units.MetresPerFoot;
    private const double FillerStepM = 1000 * Units.MetresPerFoot;
    private const double ShiftM = 100 * Units.MetresPerFoot;
    private const double ClearCopyBaseM = 39_000 * Units.MetresPerFoot;

    /// <summary>
    /// Broken cloud as heaps. Flat cloud is drawn without gaps whatever its cover, and heaps show them only from 5 oktas
    /// down. P3D draws heaps taller than asked, which is the price.
    /// </summary>
    public static IReadOnlyList<CloudLayer> WithGaps(IReadOnlyList<CloudLayer> clouds) =>
        [.. clouds.Select(c => c is { Type: CloudType.ST, Oktas: < Overcast } ? c with { Type = CloudType.CU, Oktas = Math.Min(c.Oktas, c.Oktas == Overcast - 1 ? 6 : 5) } : c)];

    /// <summary>A sky in which every layer differs from the real one, just enough for P3D to notice.</summary>
    public static IReadOnlyList<CloudLayer> NearCopy(IReadOnlyList<CloudLayer> clouds) => clouds.Count == 0
        ? [new CloudLayer(CloudType.CI, 1, ClearCopyBaseM, TopM: ClearCopyBaseM + (20 * ShiftM))]
        : [.. clouds.Select(c => c with { BaseM = c.BaseM + ShiftM, TopM = c.TopM + ShiftM })];

    /// <summary>Takes the places that are left with faint cloud far above everything, so that no old layer stays.</summary>
    public static IReadOnlyList<CloudLayer> Fill(IReadOnlyList<CloudLayer> clouds, int places, bool nearCopy)
    {
        var kept = clouds.Take(MostPlaces).ToList();
        var baseM = Math.Max(FillerBaseM, kept.Max(c => c.TopM ?? c.BaseM) + FillerStepM);
        if (nearCopy)
        {
            baseM += ShiftM;
        }

        while (kept.Count < Math.Min(places, MostPlaces))
        {
            kept.Add(new CloudLayer(CloudType.CI, 1, baseM, TopM: baseM + FillerDepthM));
            baseM += FillerStepM;
        }

        return kept;
    }
}
