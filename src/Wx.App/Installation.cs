namespace Wx.App;

/// <summary>Setup could not finish, for a reason the user can do something about.</summary>
public sealed class SetupException(string message, Exception inner) : Exception(message, inner);

/// <summary>Puts the app and its add-on for P3D in place, and takes them away. Touches no other files.</summary>
/// <param name="dataFolder">Holds settings, log and downloads. The app is in a folder of its own inside it.</param>
/// <param name="addOnFolder">P3D finds the add-on here by itself.</param>
public sealed class Installation(string dataFolder, string addOnFolder)
{
    public const string AppName = "P3DLiveWeather.exe";
    public const string BridgeName = "WxBridge.dll";
    private static readonly string[] AddOnNames = ["WxClouds.dll", "add-on.xml"];

    public static Installation Standard { get; } = new(
        Sources.SourceOptions.DefaultDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Prepar3D v5 Add-ons", "P3D Live Weather"));

    public string AppPath => Path.Combine(AppFolder, AppName);

    public bool IsInstalled => File.Exists(AppPath);

    private string AppFolder => Path.Combine(dataFolder, "app");

    /// <summary>Installs, updates or repairs. Files that are already right are left alone, so P3D may run unless the add-on changes.</summary>
    /// <param name="open">Opens one of our files by name.</param>
    /// <exception cref="SetupException">A file is in use or cannot be written.</exception>
    public void Install(Func<string, Stream> open)
    {
        // P3D is the likeliest to be in the way, so its files come first.
        foreach (var name in AddOnNames)
        {
            Put(Path.Combine(addOnFolder, name), () => open(name), "Close Prepar3D and try again.");
        }

        foreach (var name in new[] { BridgeName, AppName })
        {
            Put(Path.Combine(AppFolder, name), () => open(name), "Exit P3D Live Weather and try again.");
        }
    }

    /// <exception cref="SetupException">A file is in use.</exception>
    public void Uninstall(bool alsoData)
    {
        foreach (var name in AddOnNames)
        {
            Remove(Path.Combine(addOnFolder, name), "Close Prepar3D and try again.");
        }

        RemoveIfEmpty(addOnFolder);
        foreach (var name in new[] { BridgeName, AppName })
        {
            Remove(Path.Combine(AppFolder, name), "Exit P3D Live Weather and try again.");
        }

        RemoveIfEmpty(AppFolder);
        if (alsoData)
        {
            const string Advice = "Close whatever has it open and try again.";
            Remove(Path.Combine(dataFolder, "config.json"), Advice);
            Remove(Path.Combine(dataFolder, "live.log"), Advice);
            Remove(Path.Combine(dataFolder, "live.log.old"), Advice);
            var cache = Path.Combine(dataFolder, "cache");
            if (Directory.Exists(cache))
            {
                Try(() => Directory.Delete(cache, recursive: true), cache, Advice);
            }

            RemoveIfEmpty(dataFolder);
        }
    }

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

    private static void Remove(string path, string advice)
    {
        if (File.Exists(path))
        {
            Try(() => File.Delete(path), path, advice);
        }
    }

    private static void RemoveIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    private static void Try(Action action, string what, string advice)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SetupException($"Could not change {what}. {advice}\n\n{exception.Message}", exception);
        }
    }
}
