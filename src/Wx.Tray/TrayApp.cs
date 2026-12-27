using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Wx.App;
using Wx.Core;

namespace Wx.Tray;

/// <summary>The icon beside the clock. Live weather starts with it.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly LiveRunner runner;
    private readonly StatusWindow window;
    private readonly NotifyIcon icon;
    private readonly ToolStripMenuItem startStop = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 1000 };
    private readonly Action<Depiction> saveDepiction;
    private readonly Action<string> log;
    private readonly Dictionary<Color, Icon> icons = [];
    private bool busy;
    private readonly Func<bool, CloudCutState> followCut;
    private bool thinClouds;
    private CloudCutState? cut;
    private bool told;

    public TrayApp(Func<Action<WeatherStatus>, Action<string>, CancellationToken, Task> run, Func<Depiction> loadDepiction, Action<Depiction> saveDepiction, bool syncTime, Action<bool> saveSyncTime, bool thinClouds, Action<bool> saveThinClouds, Func<bool, CloudCutState> followCut, Action<string> writeLog)
    {
        window = new StatusWindow(loadDepiction(), syncTime, thinClouds);
        _ = window.Handle; // Made now, so that other threads can hand it work.
        this.saveDepiction = saveDepiction;
        (this.thinClouds, this.followCut) = (thinClouds, followCut);
        log = text =>
        {
            writeLog(text);
            window.AddLog(DateTimeOffset.UtcNow, text);
        };
        runner = new LiveRunner((report, stop) => run(report, log, stop), log, TimeSpan.FromSeconds(15));

        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
        menu.Items.Add("Show status", null, (_, _) => ShowWindow());
        menu.Items.Add(startStop);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Do(ExitAsync));
        icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowWindow();
            }
        };
        startStop.Click += (_, _) => Do(ToggleAsync);
        window.ToggleAsked += () => Do(ToggleAsync);
        window.DepictionChosen += chosen => Do(() => ChangeDepictionAsync(chosen, loadDepiction));
        window.SyncTimeChosen += chosen => ChangeSyncTime(chosen, saveSyncTime);
        window.ThinCloudsChosen += chosen => ChangeThinClouds(chosen, saveThinClouds);
        refresh.Tick += (_, _) => Refresh();
        refresh.Start();
        log("Started.");
        runner.Start();
        Refresh();
        window.Show();
    }

    /// <summary>Can be called from any thread.</summary>
    public void ShowWindow()
    {
        if (window.IsDisposed)
        {
            return;
        }

        window.BeginInvoke(() =>
        {
            window.Show();
            window.WindowState = FormWindowState.Normal;
            window.Activate();
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            icon.Dispose();
            window.Dispose();
            foreach (var used in icons.Values)
            {
                used.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private void Refresh()
    {
        var status = runner.Status;
        window.ShowStatus(status, runner.IsOn, DateTimeOffset.UtcNow);
        startStop.Text = runner.IsOn ? "Stop live weather" : "Start live weather";
        var colour = status.NeedsAttention ? Theme.Accent : status.State == WeatherState.Live ? Color.LimeGreen : Color.LightGray;
        if (!icons.TryGetValue(colour, out var image))
        {
            icons[colour] = image = CloudIcon(colour);
        }

        icon.Icon = image;
        icon.Text = $"P3D Live Weather\n{status.Headline}"; // Up to 127 characters.

        FollowCut();

        // Said once, as the window is usually hidden in flight.
        if (status.State == WeatherState.LeftAlone && !told)
        {
            icon.ShowBalloonTip(10_000, "P3D Live Weather", status.Headline, ToolTipIcon.Warning);
        }

        told = status.State == WeatherState.LeftAlone;
    }

    private async Task ToggleAsync()
    {
        if (runner.IsOn)
        {
            await runner.StopAsync();
            log("Live weather stopped.");
        }
        else
        {
            log("Live weather started.");
            runner.Start();
        }
    }

    private async Task ChangeDepictionAsync(Depiction chosen, Func<Depiction> load)
    {
        try
        {
            saveDepiction(chosen);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            log($"The setting was not saved: {exception.Message}");
            window.ShowDepiction(load());
            return;
        }

        if (runner.IsOn)
        {
            await runner.StopAsync();
            runner.Start();
        }
    }

    private void ChangeSyncTime(bool chosen, Action<bool> save)
    {
        try
        {
            save(chosen);
            log(chosen ? "Keeping P3D's clock on real time." : "Leaving P3D's clock alone.");
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            log($"The setting was not saved: {exception.Message}");
            window.ShowSyncTime(!chosen);
        }
    }

    private void ChangeThinClouds(bool chosen, Action<bool> save)
    {
        try
        {
            save(chosen);
            (thinClouds, cut) = (chosen, null);
            FollowCut();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            log($"The setting was not saved: {exception.Message}");
            window.ShowThinClouds(!chosen);
        }
    }

    /// <summary>P3D may be closed at any time, and only then can its cloud settings change. Looking costs a few milliseconds.</summary>
    private void FollowCut()
    {
        var now = followCut(thinClouds);
        if (now != cut)
        {
            cut = now;
            window.ShowCut(thinClouds, now);
            log(StatusWindow.Describe(thinClouds, now));
        }
    }

    private async Task ExitAsync()
    {
        await runner.StopAsync();
        log("Exited.");
        ExitThread();
    }

    /// <summary>One thing at a time: stopping can take a moment, and a second click must not start another.</summary>
    private async void Do(Func<Task> action)
    {
        if (busy)
        {
            return;
        }

        busy = true;
        window.Enabled = false;
        try
        {
            await action();
        }
        finally
        {
            busy = false;
            if (!window.IsDisposed)
            {
                window.Enabled = true;
                Refresh();
            }
        }
    }

    private static Icon CloudIcon(Color colour)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var fill = new SolidBrush(colour))
        using (var edge = new Pen(Color.FromArgb(60, 60, 60), 4) { LineJoin = LineJoin.Round })
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle[] parts = [new(2, 13, 14, 14), new(8, 5, 16, 16), new(17, 12, 13, 15), new(8, 16, 16, 11)];
            foreach (var part in parts)
            {
                graphics.DrawEllipse(edge, part);
            }

            foreach (var part in parts)
            {
                graphics.FillEllipse(fill, part);
            }
        }

        // An icon made from a handle does not free it, so keep a copy that does.
        var handle = bitmap.GetHicon();
        using var borrowed = Icon.FromHandle(handle);
        var own = (Icon)borrowed.Clone();
        DestroyIcon(handle);
        return own;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
