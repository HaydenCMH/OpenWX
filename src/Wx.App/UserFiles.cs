using System.Text.Json;
using System.Text.Json.Nodes;
using Wx.Core;

namespace Wx.App;

/// <summary>Changes single values in config.json and leaves the user's others alone.</summary>
public static class ConfigFile
{
    /// <exception cref="JsonException">The file is not valid, and was left as it is.</exception>
    public static void SaveDepiction(string path, Depiction depiction) => Save(path, nameof(EngineOptions.Depiction), depiction.ToString());

    /// <exception cref="JsonException">The file is not valid, and was left as it is.</exception>
    public static void SaveSyncTime(string path, bool syncTime) => Save(path, nameof(EngineOptions.SyncTime), syncTime);

    /// <exception cref="JsonException">The file is not valid, and was left as it is.</exception>
    public static void SaveThinClouds(string path, bool thinClouds) => Save(path, nameof(EngineOptions.ThinClouds), thinClouds);

    private static void Save(string path, string name, JsonNode value)
    {
        var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException($"{path} does not hold settings.") : [];
        root[name] = value;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var fresh = path + ".new";
        File.WriteAllText(fresh, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(fresh, path, overwrite: true);
    }
}

/// <summary>A log that never grows past two files of a megabyte, and never causes trouble itself.</summary>
public sealed class LogFile(string path, TimeProvider clock)
{
    public const long LargestBytes = 1_000_000;

    private readonly Lock oneAtATime = new();

    public void Write(string text)
    {
        lock (oneAtATime)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > LargestBytes)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                File.AppendAllText(path, $"{clock.GetUtcNow():yyyy-MM-dd HH:mm:ss}Z {text}{Environment.NewLine}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Weather matters more than its log.
            }
        }
    }
}
