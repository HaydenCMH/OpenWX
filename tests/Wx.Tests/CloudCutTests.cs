using System.Text;
using Wx.App;

namespace Wx.Tests;

/// <summary>P3D's cloud settings, changed and put back. The file here only looks like P3D's: UTF-16, Windows line ends, a comment that names the keys.</summary>
public sealed class CloudCutTests : IDisposable
{
    private const string Theirs = """
        // upper_density           - The proportion of cloud density retained.

        [Global]
        godrays_grid = 64,32,32

        [Cumulonimbus]
        distribution_base_layer = 0.5
        distribution_transition = 0.25
        upper_density = 0.8

        [Stratus]
        distribution_base_layer = 0.5
        distribution_transition = 0.25
        worley_scale = 0.5
        upper_density = 0.25

        [Cumulus]
        distribution_base_layer = 0.5
        distribution_transition = 0.25
        upper_density = 0.75
        """;

    private readonly string folder = Directory.CreateTempSubdirectory("wx-cut-").FullName;
    private bool simRuns;

    private string Cfg => Path.Combine(folder, "VolumetricClouds.cfg");

    private string Copy => Path.Combine(folder, "ours", "original.cfg");

    private CloudCut Cut => new(Cfg, Copy, () => simRuns);

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void OnlyTheSixValuesChangeAndAllComesBack()
    {
        Put(Theirs);
        var before = File.ReadAllBytes(Cfg);
        Assert.False(Cut.IsApplied);
        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: true));
        Assert.True(Cut.IsApplied);
        Assert.Equal(before, File.ReadAllBytes(Copy));
        var changed = Lines(Theirs).Zip(Lines(File.ReadAllText(Cfg))).Where(p => p.First != p.Second).Select(p => p.Second);
        Assert.Equal(["distribution_base_layer = 0.1", "distribution_transition = 0.1", "upper_density = 0.0", "distribution_base_layer = 0.3", "distribution_transition = 0.2", "upper_density = 0.1"], changed);

        var written = File.GetLastWriteTimeUtc(Cfg);
        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: true)); // Again and again without writing.
        Assert.Equal(written, File.GetLastWriteTimeUtc(Cfg));

        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: false));
        Assert.Equal(before, File.ReadAllBytes(Cfg));
        Assert.False(File.Exists(Copy));
        Assert.Equal(["VolumetricClouds.cfg"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void NothingChangesWhileP3DRuns()
    {
        Put(Theirs);
        simRuns = true;
        Assert.Equal(CloudCutState.WaitingForSimToClose, Cut.Follow(wanted: true));
        Assert.Equal((Theirs, false), (File.ReadAllText(Cfg), File.Exists(Copy)));
        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: false));
        simRuns = false;
        Cut.Follow(wanted: true);
        simRuns = true;
        Assert.Equal(CloudCutState.WaitingForSimToClose, Cut.Follow(wanted: false));
        Assert.True(Cut.IsApplied);
        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: true));
    }

    [Fact]
    public void WhatOthersChangedSinceStaysTheirs()
    {
        Put(Theirs);
        Cut.Follow(wanted: true);
        Put(File.ReadAllText(Cfg).Replace("upper_density = 0.0", "upper_density = 0.4", StringComparison.Ordinal).Replace("worley_scale = 0.5", "worley_scale = 2", StringComparison.Ordinal));
        Assert.False(Cut.IsApplied);
        var expected = Theirs.Replace("upper_density = 0.25", "upper_density = 0.4", StringComparison.Ordinal).Replace("worley_scale = 0.5", "worley_scale = 2", StringComparison.Ordinal);

        // Applied over theirs again, and put back to theirs, not to the first copy.
        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: true));
        Assert.True(Cut.IsApplied);
        Assert.Equal(expected, File.ReadAllText(Copy));
        Cut.Follow(wanted: false);
        Assert.Equal(expected, File.ReadAllText(Cfg));
    }

    [Fact]
    public void AFileWeDoNotKnowIsLeftAlone()
    {
        Assert.Equal(CloudCutState.Unavailable, Cut.Follow(wanted: true));
        foreach (var odd in new[] { "", "[Stratus]\r\nupper_density = 0.25", Theirs + "\nupper_density = 0.5", Theirs.Replace("upper_density = 0.75", "upper_density = high", StringComparison.Ordinal) })
        {
            Put(odd);
            Assert.Equal(CloudCutState.Unavailable, Cut.Follow(wanted: true));
            Assert.Equal((odd, false, false), (File.ReadAllText(Cfg), File.Exists(Copy), Cut.IsApplied));
        }
    }

    [Fact]
    public void AFileInUseIsTriedAgain()
    {
        Put(Theirs);
        using (new FileStream(Cfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(CloudCutState.Blocked, Cut.Follow(wanted: true));
            Assert.False(Cut.IsApplied);
        }

        // It can be read but not replaced: the copy is made first, and is still right afterwards.
        using (new FileStream(Cfg, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(CloudCutState.Blocked, Cut.Follow(wanted: true));
            Assert.Equal(Theirs, File.ReadAllText(Cfg));
        }

        Assert.Equal(CloudCutState.InPlace, Cut.Follow(wanted: true));
        Cut.Follow(wanted: false);
        Assert.Equal(Theirs, File.ReadAllText(Cfg));
    }

    private static string[] Lines(string text) => text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

    private void Put(string text) => File.WriteAllText(Cfg, text, Encoding.Unicode);
}
