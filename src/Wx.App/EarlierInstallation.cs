namespace Wx.App;

/// <summary>
/// What versions up to 0.7.1 installed, when the app was called P3D Live Weather. Setup moves the settings over and removes
/// the rest. Each step can be done again, so an attempt that failed halfway is finished by the next one.
/// </summary>
public sealed class EarlierInstallation(string dataFolder, string addOnFolder, WindowsEntries entries)
{
    /// <summary>Held by the old app while it runs.</summary>
    public const string AppLockName = @"Local\P3DLiveWeather.App";
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\P3DLiveWeather";
    private const string AppName = "P3DLiveWeather.exe";
    private const string Name = "P3D Live Weather";
    private const string Advice = "Close whatever has it open and try again.";

    // The first is the only copy of the user's own cloud settings. Without it the new app would take ours for theirs.
    private static readonly string[] DataNames = ["VolumetricClouds.original.cfg", "config.json", "live.log", "live.log.old"];

    public static EarlierInstallation Standard { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "P3DLiveWeather"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Prepar3D v5 Add-ons", Name),
        new WindowsEntries(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{Name}.lnk"), Microsoft.Win32.Registry.CurrentUser, KeyPath));

    public bool IsThere => File.Exists(Path.Combine(dataFolder, "app", AppName));

    /// <summary>P3D would load the old add-on beside the new one.</summary>
    /// <exception cref="SetupException">P3D has it open.</exception>
    public void RemoveAddOn()
    {
        foreach (var name in new[] { "WxClouds.dll", "add-on.xml" })
        {
            Installation.Remove(Path.Combine(addOnFolder, name), "Close Prepar3D and try again.");
        }

        Installation.RemoveIfEmpty(addOnFolder);
    }

    /// <summary>Moves settings, log and the copy of P3D's cloud settings. What is already there is kept, and the old file stays.</summary>
    /// <exception cref="SetupException">A file is in use.</exception>
    public void MoveDataTo(string newFolder)
    {
        foreach (var name in DataNames)
        {
            var (from, to) = (Path.Combine(dataFolder, name), Path.Combine(newFolder, name));
            if (File.Exists(from) && !File.Exists(to))
            {
                Installation.Try(
                    () =>
                    {
                        Directory.CreateDirectory(newFolder);
                        File.Move(from, to);
                    },
                    from,
                    Advice);
            }
        }
    }

    /// <summary>Removes the old app, its downloads and its entries in Windows.</summary>
    /// <exception cref="SetupException">A file is in use.</exception>
    public void RemoveApp()
    {
        var app = Path.Combine(dataFolder, "app");
        foreach (var name in new[] { Installation.BridgeName, AppName })
        {
            Installation.Remove(Path.Combine(app, name), "Exit P3D Live Weather and try again.");
        }

        Installation.RemoveIfEmpty(app);
        var cache = Path.Combine(dataFolder, "cache");
        if (Directory.Exists(cache))
        {
            Installation.Try(() => Directory.Delete(cache, recursive: true), cache, Advice);
        }

        Installation.RemoveIfEmpty(dataFolder);
        Installation.Try(entries.Remove, "the Start menu or the list of installed apps", "Try again.");
    }
}
