using System.Diagnostics;

namespace Wx.App;

/// <summary>Setup could not finish, for a reason the user can do something about.</summary>
public sealed class SetupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Puts the app, its add-on for P3D and its entries in Windows in place, and takes them away. Touches nothing else.</summary>
/// <param name="dataFolder">Holds settings, log and downloads. The app is in a folder of its own inside it.</param>
/// <param name="addOnFolder">P3D finds the add-on here by itself.</param>
/// <param name="cloudCut">The app applies it when it runs. Here it is only taken back.</param>
/// <param name="earlier">What versions under the old name left. Installing replaces it.</param>
public sealed class Installation(string dataFolder, string addOnFolder, WindowsEntries entries, CloudCut cloudCut, EarlierInstallation? earlier = null)
{
    public const string AppName = "OpenWX.exe";
    public const string BridgeName = "WxBridge.dll";
    private static readonly string[] AddOnNames = ["WxClouds.dll", "add-on.xml"];

    public static Installation Standard { get; } = new(
        Sources.SourceOptions.DefaultDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Prepar3D v5 Add-ons", "OpenWX"),
        WindowsEntries.Standard,
        CloudCut.Standard,
        EarlierInstallation.Standard);

    public string AppPath => Path.Combine(AppFolder, AppName);

    public bool IsInstalled => File.Exists(AppPath);

    /// <summary>Whether installing replaces a version under the old name.</summary>
    public bool ReplacesEarlier => earlier?.IsThere == true;

    private string AppFolder => Path.Combine(dataFolder, "app");

    /// <summary>Installs, updates or repairs. Files that are already right are left alone, so P3D may run unless the add-on changes.</summary>
    /// <param name="open">Opens one of our files by name.</param>
    /// <exception cref="SetupException">A file is in use or cannot be written.</exception>
    public void Install(Func<string, Stream> open, string version)
    {
        // P3D is the likeliest to be in the way, so its files come first. The data is moved before the new app can start.
        earlier?.RemoveAddOn();
        earlier?.MoveDataTo(dataFolder);
        foreach (var name in AddOnNames)
        {
            Put(Path.Combine(addOnFolder, name), () => open(name), "Close Prepar3D and try again.");
        }

        foreach (var name in new[] { BridgeName, AppName })
        {
            Put(Path.Combine(AppFolder, name), () => open(name), "Exit OpenWX and try again.");
        }

        earlier?.RemoveApp();
        Try(() => entries.Add(AppPath, version), "the Start menu or the list of installed apps", "Try again.");
    }

    /// <param name="runningPath">The program doing this. If that is the installed app, it stays until <see cref="RemoveAppAfterExit"/>.</param>
    /// <returns>True if the app itself is still there for that reason.</returns>
    /// <exception cref="SetupException">A file is in use. The entries in Windows are then still there, to try again from.</exception>
    public bool Uninstall(bool alsoData, string? runningPath)
    {
        // First, as only the app could do it later. If the file itself is gone or unreadable, there is nothing to put back.
        if (cloudCut.Follow(wanted: false) is CloudCutState.WaitingForSimToClose or CloudCutState.Blocked)
        {
            throw new SetupException("Prepar3D's cloud settings could not be put back. Close Prepar3D and try again.");
        }

        var isRunning = IsInstalled && string.Equals(runningPath, AppPath, StringComparison.OrdinalIgnoreCase);
        foreach (var name in AddOnNames)
        {
            Remove(Path.Combine(addOnFolder, name), "Close Prepar3D and try again.");
        }

        RemoveIfEmpty(addOnFolder);
        foreach (var name in isRunning ? [BridgeName] : new[] { BridgeName, AppName })
        {
            Remove(Path.Combine(AppFolder, name), "Exit OpenWX and try again.");
        }

        RemoveIfEmpty(AppFolder);
        if (alsoData)
        {
            const string Advice = "Close whatever has it open and try again.";
            Remove(Path.Combine(dataFolder, "config.json"), Advice);
            Remove(Path.Combine(dataFolder, "live.log"), Advice);
            Remove(Path.Combine(dataFolder, "live.log.old"), Advice);
            Remove(cloudCut.BackupPath, Advice);
            var cache = Path.Combine(dataFolder, "cache");
            if (Directory.Exists(cache))
            {
                Try(() => Directory.Delete(cache, recursive: true), cache, Advice);
            }

            RemoveIfEmpty(dataFolder);
        }

        Try(entries.Remove, "the Start menu or the list of installed apps", "Try again.");
        return isRunning;
    }

    /// <summary>
    /// A running program cannot delete itself, so Windows' command line waits for it to end and does it. The command holds
    /// only fixed names, as a folder's name could mean something else there. Folders go only if they are empty.
    /// </summary>
    public Process? RemoveAppAfterExit() => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
    {
        Arguments = $"/d /c \"(for /l %i in (1,1,30) do @if exist {AppName} (del {AppName} & if exist {AppName} ping -n 2 127.0.0.1)) & cd .. & rmdir app & cd .. & rmdir OpenWX\"",
        WorkingDirectory = AppFolder,
        UseShellExecute = false,
        CreateNoWindow = true,
    });

    private static void Put(string path, Func<Stream> open, string advice)
    {
        if (IsSame(path, open))
        {
            return;
        }

        // Written in full beside it first, so a full disk cannot leave half a file.
        var fresh = path + ".new";
        try
        {
            Try(
                () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var from = open())
                    using (var to = File.Create(fresh))
                    {
                        from.CopyTo(to);
                    }

                    File.Move(fresh, path, overwrite: true);
                },
                path,
                advice);
        }
        finally
        {
            try
            {
                File.Delete(fresh);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The reason it failed is the one worth telling.
            }
        }
    }

    private static bool IsSame(string path, Func<Stream> open)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var ours = open();
            using var theirs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ours.Length == theirs.Length && System.Security.Cryptography.SHA256.HashData(ours).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(theirs));
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal static void Remove(string path, string advice)
    {
        if (File.Exists(path))
        {
            Try(() => File.Delete(path), path, advice);
        }
    }

    internal static void RemoveIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    internal static void Try(Action action, string what, string advice)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
        {
            throw new SetupException($"Could not change {what}. {advice}\n\n{exception.Message}", exception);
        }
    }
}
