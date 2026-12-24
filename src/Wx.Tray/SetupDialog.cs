using System.Reflection;
using Wx.App;

namespace Wx.Tray;

/// <summary>What the downloaded file shows: install, start or uninstall.</summary>
internal static class SetupDialog
{
    private const string Install = "Install";
    private const string Update = "Update or repair";
    private const string Start = "Start";
    private const string Remove = "Uninstall";
    private const string Cancel = "Cancel";

    private static string Version => Application.ProductVersion.Split('+')[0];

    public static void Run(Installation installation, Func<bool> isAppRunning, Action start)
    {
        var (chosen, _) = QuestionWindow.Ask(
            $"P3D Live Weather {Version}",
            "Real weather for Prepar3D v5. It installs for you only, and changes none of P3D's own files.\n\nClose Prepar3D before you install or uninstall.",
            null,
            installation.IsInstalled ? [Start, Update, Remove, Cancel] : [Install, Cancel]);
        if (chosen == Start)
        {
            start();
        }

        if (chosen is not (Install or Update or Remove))
        {
            return;
        }

        Do(isAppRunning, () =>
        {
            if (chosen == Remove)
            {
                AskAndUninstall(installation);
                return;
            }

            installation.Install(Open, Version);
            Tell("Installed", "Start Prepar3D. If it asks whether to allow the add-on, say yes.\n\nP3D Live Weather starts now, and stays beside the clock. You can also find it in the Start menu.");
            start();
        });
    }

    /// <summary>What Windows' list of installed apps starts.</summary>
    public static void Uninstall(Installation installation, Func<bool> isAppRunning) => Do(isAppRunning, () => AskAndUninstall(installation));

    private static void Do(Func<bool> isAppRunning, Action action)
    {
        try
        {
            if (isAppRunning())
            {
                Tell("P3D Live Weather is running", "Right-click its icon beside the clock, choose Exit, and try again.");
            }
            else
            {
                action();
            }
        }
        catch (Exception exception) when (exception is SetupException or IOException or UnauthorizedAccessException)
        {
            Tell("That did not work", exception.Message);
        }
    }

    private static void AskAndUninstall(Installation installation)
    {
        var (chosen, alsoData) = QuestionWindow.Ask(
            "Uninstall P3D Live Weather?",
            "This removes the app and its add-on for Prepar3D.",
            "Also remove settings, the log and downloaded weather",
            Remove,
            Cancel);
        if (chosen == Remove)
        {
            var remains = installation.Uninstall(alsoData, Environment.ProcessPath);
            Tell("Uninstalled", "P3D Live Weather and its add-on are gone.");
            if (remains)
            {
                installation.RemoveAppAfterExit()?.Dispose();
            }
        }
    }

    private static void Tell(string heading, string text) => QuestionWindow.Ask(heading, text, null, "OK");

    /// <summary>The app is this very file. The others are packed inside it.</summary>
    private static Stream Open(string name) => name == Installation.AppName
        ? new FileStream(Environment.ProcessPath!, FileMode.Open, FileAccess.Read, FileShare.Read)
        : Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new IOException($"{name} is not in this file. Build it with ./build.ps1 -Installer.");
}
