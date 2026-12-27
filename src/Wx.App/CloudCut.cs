using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wx.App;

public enum CloudCutState
{
    /// <summary>P3D's file is as the user wants it. If P3D runs, it has read it so.</summary>
    InPlace,

    /// <summary>P3D reads its file only when it starts, so nothing is changed until it is closed.</summary>
    WaitingForSimToClose,

    /// <summary>The file is missing or not as we know it, and was left alone.</summary>
    Unavailable,

    /// <summary>The file could not be read or written just now.</summary>
    Blocked,
}

/// <summary>
/// Lets P3D draw thin volumetric clouds, by cutting off their upper part in its own VolumetricClouds.cfg. Changes only the
/// values below, only while P3D is closed, and keeps a copy of the file to put them back from. So while P3D runs, the
/// file shows what it has read. See "Thin layers, through VolumetricClouds.cfg" in docs/sim-findings.md.
/// </summary>
/// <param name="path">P3D's file.</param>
/// <param name="backupPath">Where to keep the copy. It is there only while our values are in P3D's file.</param>
public sealed partial class CloudCut(string path, string backupPath, Func<bool> isSimRunning)
{
    // Flat cloud can be cut hard. Heaps close above each other would merge then. Storms stay as P3D has them.
    // When these change, a file with the old ones must first be put back, or they would be taken for the user's.
    private static readonly (string Section, string Key, string Value)[] Cuts =
    [
        ("Stratus", "distribution_base_layer", "0.1"),
        ("Stratus", "distribution_transition", "0.1"),
        ("Stratus", "upper_density", "0.0"),
        ("Cumulus", "distribution_base_layer", "0.3"),
        ("Cumulus", "distribution_transition", "0.2"),
        ("Cumulus", "upper_density", "0.1"),
    ];

    public static CloudCut Standard { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lockheed Martin", "Prepar3D v5", "VolumetricClouds.cfg"),
        Path.Combine(Sources.SourceOptions.DefaultDirectory, "VolumetricClouds.original.cfg"),
        IsPrepar3DRunning);

    /// <summary>The file as it was without us.</summary>
    public string BackupPath => backupPath;

    /// <summary>Whether P3D's file has all our values. While P3D runs, that is how it draws clouds.</summary>
    public bool IsApplied
    {
        get
        {
            try
            {
                return File.Exists(path) && Values(Read(path).Text) is { } values && Cuts.All(c => IsOurs(c, values[(c.Section, c.Key)].Value));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Brings the file to what the user wants if it can be done now. Call it again and again: P3D may close, or another program change the file.</summary>
    public CloudCutState Follow(bool wanted)
    {
        try
        {
            if (!File.Exists(path))
            {
                return CloudCutState.Unavailable;
            }

            var (text, encoding) = Read(path);
            if (Values(text) is null)
            {
                return CloudCutState.Unavailable;
            }

            // Without a copy, nothing in the file is from us, even if a value happens to be the same.
            var backup = File.Exists(backupPath) ? Read(backupPath).Text : null;
            var original = backup is null ? text : PutBack(text, backup);
            var target = wanted ? Apply(original) : original;
            if (target == text && (wanted ? backup is not null : backup is null))
            {
                return CloudCutState.InPlace;
            }

            if (isSimRunning())
            {
                return CloudCutState.WaitingForSimToClose;
            }

            if (wanted)
            {
                Write(backupPath, original, encoding);
            }

            if (target != text)
            {
                Write(path, target, encoding);
            }

            if (!wanted)
            {
                File.Delete(backupPath);
            }

            return CloudCutState.InPlace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return CloudCutState.Blocked;
        }
    }

    private static bool IsPrepar3DRunning()
    {
        var found = Process.GetProcessesByName("Prepar3D");
        foreach (var process in found)
        {
            process.Dispose();
        }

        return found.Length > 0;
    }

    private static string Apply(string text) => Change(text, _ => true, c => c.Value);

    /// <summary>What still has our value gets the one from the copy. Whatever was changed since is someone else's, and stays.</summary>
    private static string PutBack(string text, string backup)
    {
        var (now, before) = (Values(text)!, Values(backup));
        return before is null ? text : Change(text, c => IsOurs(c, now[(c.Section, c.Key)].Value), c => before[(c.Section, c.Key)].Value);
    }

    private static string Change(string text, Func<(string Section, string Key, string Value), bool> which, Func<(string Section, string Key, string Value), string> value)
    {
        var values = Values(text)!;
        foreach (var cut in Cuts.Where(which).OrderByDescending(c => values[(c.Section, c.Key)].Index))
        {
            var old = values[(cut.Section, cut.Key)];
            text = text[..old.Index] + value(cut) + text[(old.Index + old.Length)..];
        }

        return text;
    }

    private static bool IsOurs((string Section, string Key, string Value) cut, string value) =>
        double.Parse(value, CultureInfo.InvariantCulture) == double.Parse(cut.Value, CultureInfo.InvariantCulture);

    /// <summary>Where each value we change is. Null unless every one is there exactly once, as a number.</summary>
    private static Dictionary<(string Section, string Key), Capture>? Values(string text)
    {
        var found = new Dictionary<(string Section, string Key), Capture>();
        var section = "";
        foreach (Match line in Line().Matches(text))
        {
            if (line.Groups["section"].Success)
            {
                section = line.Groups["section"].Value;
            }
            else if (Cuts.Any(c => c.Section == section && c.Key == line.Groups["key"].Value) && !found.TryAdd((section, line.Groups["key"].Value), line.Groups["value"]))
            {
                return null;
            }
        }

        return found.Count == Cuts.Length ? found : null;
    }

    [GeneratedRegex(@"^[ \t]*(?:\[(?<section>[^\]\r\n]+)\]|(?<key>\w+)[ \t]*=[ \t]*(?<value>-?[0-9]+(?:\.[0-9]*)?)[ \t]*(?=\r?$))", RegexOptions.Multiline)]
    private static partial Regex Line();

    private static (string Text, Encoding Encoding) Read(string file)
    {
        // P3D writes UTF-16 with a mark. Without any mark, each byte is kept as it is.
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        return (text, reader.CurrentEncoding);
    }

    private static void Write(string file, string text, Encoding encoding)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var fresh = file + ".new";
        try
        {
            File.WriteAllText(fresh, text, encoding);
            File.Move(fresh, file, overwrite: true);
        }
        finally
        {
            File.Delete(fresh); // Only there if it failed.
        }
    }
}
