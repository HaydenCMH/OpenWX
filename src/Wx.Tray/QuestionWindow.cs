namespace Wx.Tray;

/// <summary>A message with buttons, in place of Windows' own, which cannot be dark.</summary>
internal sealed class QuestionWindow : Form
{
    private readonly TickOption? option;
    private string? chosen;

    /// <param name="buttons">From left to right. Enter presses the first and Escape the last.</param>
    public QuestionWindow(string heading, string text, string? optionText, params string[] buttons)
    {
        Theme.Apply(this);
        Text = "P3D Live Weather setup";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        (MaximizeBox, MinimizeBox) = (false, false);
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var words = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        words.Controls.Add(new Label { Text = text, AutoSize = true, MinimumSize = new Size(480, 0), MaximumSize = new Size(480, 0), UseMnemonic = false, Margin = new Padding(3, 3, 3, 6) });
        if (optionText is not null)
        {
            words.Controls.Add(option = new TickOption(optionText));
        }

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        foreach (var name in buttons)
        {
            var button = new OutlineButton(name);
            button.Click += (_, _) =>
            {
                chosen = name;
                Close();
            };
            row.Controls.Add(button);
        }

        AcceptButton = (Button)row.Controls[0];
        CancelButton = (Button)row.Controls[^1];
        var layout = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(12) };
        layout.Controls.Add(new Section(heading, words));
        layout.Controls.Add(row);
        Controls.Add(layout);
        ActiveControl = row.Controls[0];
    }

    /// <returns>The button's name, or null if the window was closed. And whether the option was ticked.</returns>
    public static (string? Chosen, bool Option) Ask(string heading, string text, string? optionText, params string[] buttons)
    {
        using var window = new QuestionWindow(heading, text, optionText, buttons);
        window.ShowDialog();
        return (window.chosen, window.option?.Checked == true);
    }
}
