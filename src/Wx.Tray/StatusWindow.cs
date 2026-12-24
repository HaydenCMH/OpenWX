using Wx.App;
using Wx.Core;

namespace Wx.Tray;

/// <summary>Shows what the weather engine is doing. Closing it only hides it.</summary>
internal sealed class StatusWindow : Form
{
    private const int LogLines = 200;

    private readonly Label headline = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
    private readonly TableLayoutPanel rows = new() { ColumnCount = 2, AutoSize = true };
    private readonly Dictionary<string, Label> values = [];
    private readonly TickChoice volumetric = new("Volumetric: one sky, with all cloud layers");
    private readonly TickChoice legacy = new("Legacy: weather differs from place to place");
    private readonly OutlineButton toggle = new("Start live weather");
    private readonly TextBox history = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ForeColor = Theme.Text, AccessibleName = "Log",
    };

    private readonly Queue<string> lines = [];
    private bool showing;

    public StatusWindow(Depiction depiction)
    {
        Theme.Apply(this);
        Text = "P3D Live Weather";
        ClientSize = new Size(600, 640);
        MinimumSize = new Size(500, 560);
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
        toggle.Click += (_, _) => ToggleAsked?.Invoke();

        var clouds = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        clouds.Controls.AddRange([volumetric, legacy, new Label { Text = "Must match the clouds chosen in P3D's own settings.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0) }]);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        buttons.Controls.Add(toggle);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 5, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var size in new[] { SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize })
        {
            layout.RowStyles.Add(new RowStyle(size, 100));
        }

        layout.Controls.Add(headline);
        layout.Controls.Add(new Section("Weather", rows));
        layout.Controls.Add(new Section("Clouds in P3D", clouds));
        layout.Controls.Add(new Section("Log", history));
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        ShowStatus(new WeatherStatus(WeatherState.Stopped), isOn: false, DateTimeOffset.UnixEpoch);
        ActiveControl = toggle;
    }

    public event Action? ToggleAsked;

    public event Action<Depiction>? DepictionChosen;

    public void ShowDepiction(Depiction depiction)
    {
        showing = true;
        (depiction == Depiction.SingleField ? volumetric : legacy).Checked = true;
        showing = false;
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
