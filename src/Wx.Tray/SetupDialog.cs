using System.Reflection;
using Wx.App;

namespace Wx.Tray;

/// <summary>What the downloaded file shows: install, start or uninstall.</summary>
internal static class SetupDialog
{
    private const string Title = "P3D Live Weather setup";

    public static void Run(Installation installation, Func<bool> isAppRunning, Action start)
    {
        var installed = installation.IsInstalled;
        var install = new TaskDialogCommandLinkButton(installed ? "Update or repair" : "Install", "Close Prepar3D first");
        var open = new TaskDialogCommandLinkButton("Start P3D Live Weather");
        var remove = new TaskDialogCommandLinkButton("Uninstall");
        var page = new TaskDialogPage
        {
            Caption = Title,
            Heading = $"P3D Live Weather {Application.ProductVersion.Split('+')[0]}",
            Text = "Real weather for Prepar3D v5. It installs for you only, and changes none of P3D's own files.",
            AllowCancel = true,
        };
        page.Buttons.Add(install);
        if (installed)
        {
            page.Buttons.Add(open);
            page.Buttons.Add(remove);
        }

        page.Buttons.Add(TaskDialogButton.Cancel);
        var chosen = TaskDialog.ShowDialog(page);
        if (chosen == open)
        {
            start();
        }
        else if (chosen == install || chosen == remove)
        {
            try
            {
                if (isAppRunning())
                {
                    Tell("P3D Live Weather is running", "Right-click its icon beside the clock, choose Exit, and try again.", TaskDialogIcon.Warning);
                }
                else if (chosen == install)
                {
                    installation.Install(Open);
                    Tell("Installed", "Start Prepar3D, then P3D Live Weather. If P3D asks whether to allow the add-on, say yes.\n\nThe app starts now, and waits beside the clock.", TaskDialogIcon.Information);
                    start();
                }
                else
                {
                    Uninstall(installation);
                }
            }
            catch (Exception exception) when (exception is SetupException or IOException or UnauthorizedAccessException)
            {
                Tell("That did not work", exception.Message, TaskDialogIcon.Error);
            }
        }
    }

    private static void Uninstall(Installation installation)
    {
        var also = new TaskDialogVerificationCheckBox("Also remove settings, the log and downloaded weather");
        var uninstall = new TaskDialogButton("Uninstall");
        var page = new TaskDialogPage
        {
            Caption = Title,
            Heading = "Uninstall P3D Live Weather?",
            Text = "This removes the app and its add-on for Prepar3D. Close Prepar3D first.",
            Verification = also,
            Buttons = { uninstall, TaskDialogButton.Cancel },
        };
        if (TaskDialog.ShowDialog(page) == uninstall)
        {
            installation.Uninstall(also.Checked);
            Tell("Uninstalled", "", TaskDialogIcon.Information);
        }
    }

    private static void Tell(string heading, string text, TaskDialogIcon icon) =>
        TaskDialog.ShowDialog(new TaskDialogPage { Caption = Title, Heading = heading, Text = text, Icon = icon, Buttons = { TaskDialogButton.OK } });

    /// <summary>The app is this very file. The others are packed inside it.</summary>
    private static Stream Open(string name) => name == Installation.AppName
        ? new FileStream(Environment.ProcessPath!, FileMode.Open, FileAccess.Read, FileShare.Read)
        : Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new IOException($"{name} is not in this file. Build it with ./build.ps1 -Installer.");
}
