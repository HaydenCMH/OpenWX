using Wx.App;
using Wx.Core;

namespace Wx.Tray;

/// <summary>Shows what the weather engine is doing. Closing it only hides it.</summary>
internal sealed class StatusWindow : Form
{
    private const int LogLines = 200;

    private readonly Label headline = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 12) };
    private readonly TableLayoutPanel rows = new() { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
    private readonly Dictionary<string, Label> values = [];
    private readonly ComboBox clouds = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330, AccessibleName = "Cloud setting in P3D" };
    private readonly Button toggle = new() { AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private readonly TextBox history = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, AccessibleName = "Log" };
    private readonly Queue<string> lines = [];
    private bool showing;

    public StatusWindow(Depiction depiction)
    {
        Text = "P3D Live Weather";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 480);
        MinimumSize = new Size(480, 420);
        StartPosition = FormStartPosition.CenterScreen;
        ShowIcon = false;
        MaximizeBox = false;
        headline.Font = new Font(Font.FontFamily, 14);

        rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        clouds.Items.AddRange(["Volumetric (one sky, all cloud layers)", "Legacy (weather differs from place to place)"]);
        ShowDepiction(depiction);
        clouds.SelectedIndexChanged += (_, _) =>
        {
            if (!showing)
            {
                DepictionChosen?.Invoke(clouds.SelectedIndex == 0 ? Depiction.SingleField : Depiction.StationGrid);
            }
        };
        toggle.Click += (_, _) => ToggleAsked?.Invoke();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 5, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(headline);
        layout.Controls.Add(rows);
        layout.Controls.Add(new Label { Text = "Volumetric Clouds in P3D's graphics settings must match \"Clouds in P3D\".", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 8) });
        layout.Controls.Add(toggle);
        layout.Controls.Add(history);
        Controls.Add(layout);
        ShowStatus(new WeatherStatus(WeatherState.Stopped), isOn: false, DateTimeOffset.UnixEpoch);
        AddRow("Clouds in P3D", clouds);
    }

    public event Action? ToggleAsked;

    public event Action<Depiction>? DepictionChosen;

    public void ShowDepiction(Depiction depiction)
    {
        showing = true;
        clouds.SelectedIndex = depiction == Depiction.SingleField ? 0 : 1;
        showing = false;
    }

    public void ShowStatus(WeatherStatus status, bool isOn, DateTimeOffset now)
    {
        headline.Text = status.Headline;
        toggle.Text = isOn ? "Stop live weather" : "Start live weather";
        foreach (var (name, value) in status.Lines(now))
        {
            if (!values.TryGetValue(name, out var label))
            {
                values[name] = label = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 6), UseMnemonic = false };
                AddRow(name, label);
            }

            label.Text = value;
        }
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

    private void AddRow(string name, Control value)
    {
        rows.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 3, 12, 6) });
        rows.Controls.Add(value);
    }
}
