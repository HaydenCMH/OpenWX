using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Wx.Tray;

/// <summary>Colours and controls that look like the settings screen of P3D v5. Colours were read from a screenshot; no file of P3D is used.</summary>
internal static class Theme
{
    public static readonly Color Window = Color.FromArgb(0x3A, 0x3A, 0x3B);
    public static readonly Color Panel = Color.FromArgb(0x41, 0x40, 0x42);
    public static readonly Color Dark = Color.FromArgb(0x2C, 0x2B, 0x2D);
    public static readonly Color Line = Color.FromArgb(0xCC, 0xCC, 0xCC);
    public static readonly Color Text = Color.White;
    public static readonly Color Muted = Color.FromArgb(0xB4, 0xB4, 0xB4);
    public static readonly Color Disabled = Color.FromArgb(0x7F, 0x7F, 0x7F);
    public static readonly Color Accent = Color.FromArgb(0xD9, 0x76, 0x0D);

    /// <summary>Gives a window the font and colours, and a dark title bar where Windows can.</summary>
    public static void Apply(Form form)
    {
        form.Font = new Font("Segoe UI", 9.75f);
        form.AutoScaleDimensions = new SizeF(96, 96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.BackColor = Window;
        form.ForeColor = Text;
        form.ShowIcon = false;
        form.HandleCreated += (_, _) =>
        {
            const int UseDarkMode = 20;
            var on = 1;
            _ = DwmSetWindowAttribute(form.Handle, UseDarkMode, ref on, sizeof(int));
        };
    }

    /// <summary>Dark scroll bars.</summary>
    public static void DarkenScrollBars(Control control) => control.HandleCreated += (_, _) => _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string name, string? ids);
}

/// <summary>A dark panel under a white bar with its name.</summary>
internal sealed class Section : TableLayoutPanel
{
    public Section(string title, Control content)
    {
        BackColor = Theme.Panel;
        Margin = new Padding(0, 0, 0, 10);
        Dock = DockStyle.Fill;
        AutoSize = true;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(new Label
        {
            Text = title,
            BackColor = Color.White,
            ForeColor = Color.Black,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(3, 4, 3, 4),
            Margin = Padding.Empty,
        });
        content.Margin = new Padding(12, 10, 12, 10);
        content.Dock = DockStyle.Fill;
        Controls.Add(content);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Dark);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>P3D's button: an outline that lights up.</summary>
internal sealed class OutlineButton : Button
{
    private bool hot;

    public OutlineButton(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        AutoSize = true;
        MinimumSize = new Size(120, 30);
        Padding = new Padding(10, 3, 10, 3);
        Margin = new Padding(8, 0, 0, 0);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hot = true;
        base.OnMouseEnter(e);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hot = false;
        base.OnMouseLeave(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Parent?.BackColor ?? Theme.Window);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var (box, corner) = (new Rectangle(1, 1, Width - 3, Height - 3), LogicalToDeviceUnits(5));
        using var shape = new GraphicsPath();
        shape.AddArc(box.Left, box.Top, corner, corner, 180, 90);
        shape.AddArc(box.Right - corner, box.Top, corner, corner, 270, 90);
        shape.AddArc(box.Right - corner, box.Bottom - corner, corner, corner, 0, 90);
        shape.AddArc(box.Left, box.Bottom - corner, corner, corner, 90, 90);
        shape.CloseFigure();
        using var fill = new SolidBrush(hot && Enabled ? Theme.Accent : Theme.Panel);
        using var edge = new Pen(!Enabled ? Theme.Disabled : Focused && ShowFocusCues ? Theme.Accent : Theme.Line, LogicalToDeviceUnits(1));
        graphics.FillPath(fill, shape);
        graphics.DrawPath(edge, shape);
        TextRenderer.DrawText(graphics, Text, Font, ClientRectangle, Enabled ? Theme.Text : Theme.Disabled, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>P3D's square box with an orange tick, for one choice out of several or for yes and no.</summary>
internal static class TickBox
{
    public static Size Measure(Control control)
    {
        var text = TextRenderer.MeasureText(control.Text, control.Font);
        return new Size(control.LogicalToDeviceUnits(26) + text.Width, Math.Max(text.Height, control.LogicalToDeviceUnits(20)) + control.LogicalToDeviceUnits(4));
    }

    public static void Paint(Graphics graphics, Control control, bool ticked, bool focused)
    {
        graphics.Clear(control.Parent?.BackColor ?? Theme.Panel);
        var size = control.LogicalToDeviceUnits(17);
        var box = new Rectangle(0, (control.Height - size) / 2, size, size);
        using var edge = new Pen(!control.Enabled ? Theme.Disabled : focused ? Theme.Accent : Theme.Line);
        graphics.DrawRectangle(edge, box);
        if (ticked)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var tick = new Pen(control.Enabled ? Theme.Accent : Theme.Disabled, size / 6f);
            graphics.DrawLines(tick, [new PointF(box.X + (size * 0.2f), box.Y + (size * 0.5f)), new PointF(box.X + (size * 0.42f), box.Y + (size * 0.75f)), new PointF(box.X + (size * 0.82f), box.Y + (size * 0.22f))]);
        }

        var words = new Rectangle(control.LogicalToDeviceUnits(24), 0, control.Width - control.LogicalToDeviceUnits(24), control.Height);
        TextRenderer.DrawText(graphics, control.Text, control.Font, words, control.Enabled ? Theme.Text : Theme.Disabled, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

internal sealed class TickChoice : RadioButton
{
    public TickChoice(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        (Text, AutoSize) = (text, true);
    }

    public override Size GetPreferredSize(Size proposedSize) => TickBox.Measure(this);

    protected override void OnPaint(PaintEventArgs e) => TickBox.Paint(e.Graphics, this, Checked, Focused && ShowFocusCues);
}

internal sealed class TickOption : CheckBox
{
    public TickOption(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        (Text, AutoSize) = (text, true);
    }

    public override Size GetPreferredSize(Size proposedSize) => TickBox.Measure(this);

    protected override void OnPaint(PaintEventArgs e) => TickBox.Paint(e.Graphics, this, Checked, Focused && ShowFocusCues);
}

/// <summary>The icon's menu: dark, with the chosen line in orange like P3D's list of pages.</summary>
internal sealed class DarkMenuRenderer() : ToolStripProfessionalRenderer(new Colours())
{
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Theme.Text;
        base.OnRenderItemText(e);
    }

    private sealed class Colours : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Panel;

        public override Color ImageMarginGradientBegin => Theme.Panel;

        public override Color ImageMarginGradientMiddle => Theme.Panel;

        public override Color ImageMarginGradientEnd => Theme.Panel;

        public override Color MenuBorder => Theme.Dark;

        public override Color MenuItemBorder => Theme.Accent;

        public override Color MenuItemSelected => Theme.Accent;

        public override Color SeparatorDark => Theme.Disabled;

        public override Color SeparatorLight => Theme.Panel;
    }
}
