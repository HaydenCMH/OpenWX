using System.Reflection;
using Wx.App;
using Wx.Core;

namespace Wx.Tray;

/// <summary>Shows what the weather engine is doing. Closing it only hides it.</summary>
internal sealed class StatusWindow : Form
{
    private const int LogLines = 200;
    private const int LeastLogHeight = 120;
    private const int LeastWidth = 500;

    private readonly Label headline = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
    private readonly TableLayoutPanel rows = new() { ColumnCount = 2, AutoSize = true };
    private readonly Dictionary<string, Label> values = [];
    private readonly TickChoice volumetric = new("Volumetric: one sky, with all cloud layers");
    private readonly TickChoice legacy = new("Legacy: weather differs from place to place");
    private readonly TickOption realTime = new("Keep P3D on the real time, wherever the aircraft is");
    private readonly TickOption thinner = new("Thinner clouds, by changing P3D's own cloud settings");
    private readonly Label cutState = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0) };
    private readonly OutlineButton toggle = new("Start live weather");
    private readonly TextBox history = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ForeColor = Theme.Text, AccessibleName = "Log",
    };

    private readonly TableLayoutPanel sections = new() { Dock = DockStyle.Fill, Padding = new Padding(12, 12, 12, 0), RowCount = 5, ColumnCount = 1 };
    private readonly TableLayoutPanel bottom = new() { ColumnCount = 2, RowCount = 1, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(12, 0, 12, 12) };
    private readonly Queue<string> lines = [];
    private bool showing;

    public StatusWindow(Depiction depiction, bool syncTime, bool thinClouds)
    {
        Theme.Apply(this);
        Text = "OpenWX for P3D";
        ClientSize = new Size(600, 780);
        MinimumSize = new Size(LeastWidth, 0);
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        headline.Font = new Font(Font.FontFamily, 14);
        Theme.DarkenScrollBars(history);

        rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ShowDepiction(depiction);
        volumetric.CheckedChanged += (_, _) =>
        {
            // One of the two always changes with the other.
            if (!showing)
            {
                DepictionChosen?.Invoke(volumetric.Checked ? Depiction.SingleField : Depiction.StationGrid);
            }
        };
        ShowSyncTime(syncTime);
        realTime.CheckedChanged += (_, _) =>
        {
            if (!showing)
            {
                SyncTimeChosen?.Invoke(realTime.Checked);
            }
        };
        ShowThinClouds(thinClouds);
        thinner.CheckedChanged += (_, _) =>
        {
            if (!showing)
            {
                ThinCloudsChosen?.Invoke(thinner.Checked);
            }
        };
        toggle.Click += (_, _) => ToggleAsked?.Invoke();

        var clouds = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        clouds.Controls.AddRange([volumetric, legacy, new Label { Text = "Must match the clouds chosen in P3D's own settings.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 8) }, thinner, cutState]);

        var time = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        time.Controls.AddRange([realTime, new Label { Text = "Works while live weather is on. Turn it off to fly at another time.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0) }]);

        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(new Label { Text = $"Version {Version}", AutoSize = true, ForeColor = Theme.Muted, Anchor = AnchorStyles.Left });
        bottom.Controls.Add(toggle);
        sections.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var size in new[] { SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent })
        {
            sections.RowStyles.Add(new RowStyle(size, 100));
        }

        sections.Controls.Add(headline);
        sections.Controls.Add(new Section("Weather", rows));
        sections.Controls.Add(new Section("Clouds in P3D", clouds));
        sections.Controls.Add(new Section("Time in P3D", time));
        sections.Controls.Add(new Section("Log", history));

        // The button has its own place at the bottom, so that nothing can cover it. What is added first gets what is left.
        Controls.Add(sections);
        Controls.Add(bottom);
        ShowStatus(new WeatherStatus(WeatherState.Stopped), isOn: false, DateTimeOffset.UnixEpoch);
        ActiveControl = toggle;
    }

    /// <summary>The app's version, without the commit it was built from.</summary>
    public static string Version { get; } = typeof(StatusWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public event Action? ToggleAsked;

    public event Action<Depiction>? DepictionChosen;

    public event Action<bool>? SyncTimeChosen;

    public event Action<bool>? ThinCloudsChosen;

    public static string Describe(bool thinClouds, CloudCutState cut) => (thinClouds, cut) switch
    {
        (true, CloudCutState.InPlace) => "P3D is set for thinner clouds. Your own settings are kept.",
        (false, CloudCutState.InPlace) => "P3D has your own cloud settings.",
        (_, CloudCutState.WaitingForSimToClose) => "Close P3D, wait a few seconds and start it again to apply this.",
        (_, CloudCutState.Blocked) => "P3D's cloud settings cannot be changed right now. Trying again.",
        _ => "P3D's cloud settings were not found or look different, so they are left alone.",
    };

    public void ShowDepiction(Depiction depiction)
    {
        showing = true;
        (depiction == Depiction.SingleField ? volumetric : legacy).Checked = true;
        showing = false;
    }

    public void ShowSyncTime(bool on)
    {
        showing = true;
        realTime.Checked = on;
        showing = false;
    }

    public void ShowThinClouds(bool on)
    {
        showing = true;
        thinner.Checked = on;
        showing = false;
    }

    public void ShowCut(bool thinClouds, CloudCutState cut)
    {
        cutState.Text = Describe(thinClouds, cut);
        cutState.ForeColor = cut == CloudCutState.InPlace ? Theme.Muted : Theme.Accent;
    }

    public void ShowStatus(WeatherStatus status, bool isOn, DateTimeOffset now)
    {
        headline.Text = status.Headline;
        headline.ForeColor = status.State is WeatherState.Failed or WeatherState.LeftAlone ? Theme.Accent : Theme.Text;
        toggle.Text = isOn ? "Stop live weather" : "Start live weather";
        foreach (var (name, value) in status.Lines(now))
        {
            if (!values.TryGetValue(name, out var label))
            {
                values[name] = label = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 5), UseMnemonic = false };
                rows.Controls.Add(new Label { Text = name + ":", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 3, 12, 5) });
                rows.Controls.Add(label);
            }

            label.Text = value;
        }

        values["Problem"].ForeColor = status.Problem.Length > 0 ? Theme.Accent : Theme.Text;
        values["Cloud add-on"].ForeColor = status.AddOnWorks == false ? Theme.Accent : Theme.Text;
        KeepRoom();
    }

    /// <summary>Can be called from any thread.</summary>
    public void AddLog(DateTimeOffset time, string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AddLog(time, text));
            return;
        }

        lines.Enqueue($"{time:HH:mm:ss}Z {text.ReplaceLineEndings(" ")}");
        while (lines.Count > LogLines)
        {
            lines.Dequeue();
        }

        history.Text = string.Join(Environment.NewLine, lines);
        history.Select(history.TextLength, 0);
        history.ScrollToCaret();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        KeepRoom();
    }

    /// <summary>Text wraps and grows, so how small the window may be depends on what it shows.</summary>
    private void KeepRoom()
    {
        var rowHeights = sections.GetRowHeights();
        if (rowHeights.Length < sections.RowCount || WindowState == FormWindowState.Minimized)
        {
            return;
        }

        var needed = sections.Padding.Vertical + rowHeights[..^1].Sum() + LogicalToDeviceUnits(LeastLogHeight) + bottom.Height;
        var least = new Size(LogicalToDeviceUnits(LeastWidth), Math.Min(needed + Height - ClientSize.Height, Screen.FromControl(this).WorkingArea.Height));
        if (MinimumSize != least)
        {
            MinimumSize = least;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnFormClosing(e);
    }
}
