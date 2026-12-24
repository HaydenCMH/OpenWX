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

    // Measured in P3D for heaps. See "height steps" in docs/sim-findings.md. A base just above a step still counts as below it.
    private const double HeightStepM = 625;
    private const double StepMarginM = 60;

    // Up to about 1,500 m heaps are drawn 2,000 m deep, then much deeper at once. Real towers may have that.
    private const double LowestDrawnDepthM = 1400;
    private const double TowerDepthM = 2500;

    // Layers may not overlap.
    private const double RoomM = 90;
    private const double GapM = 30;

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

    /// <summary>
    /// The same heaps with their tops drawn as low as P3D can. It draws their bottom in the middle of the step the base
    /// is in, wherever in that step, but counts the height from the base itself. So the lowest base in the step takes up
    /// to 2,000 ft off the tops and moves nothing else. Heights are above sea level, as the steps are.
    /// </summary>
    public static IReadOnlyList<CloudLayer> WithLowTops(IReadOnlyList<CloudLayer> clouds)
    {
        var layers = new List<CloudLayer>();
        foreach (var cloud in clouds)
        {
            var depthM = cloud.TopM - cloud.BaseM;
            if (cloud.Type != CloudType.CU || depthM is null or > TowerDepthM)
            {
                layers.Add(cloud);
                continue;
            }

            // Two layers in one step stay as they are, one above the other.
            var lowestM = Math.Min(cloud.BaseM, (Math.Floor(cloud.BaseM / HeightStepM) * HeightStepM) + StepMarginM);
            var baseM = layers.Count > 0 && lowestM < layers[^1].BaseM + RoomM ? cloud.BaseM : lowestM;
            layers.Add(cloud with { BaseM = baseM, TopM = baseM + Math.Min(depthM.Value, LowestDrawnDepthM) });
        }

        for (var i = 0; i + 1 < layers.Count; i++)
        {
            layers[i] = layers[i] with { TopM = Math.Min(layers[i].TopM ?? double.MaxValue, layers[i + 1].BaseM - GapM) };
        }

        return layers;
    }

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
