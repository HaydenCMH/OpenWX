using System.Text;

namespace Wx.Cli;

/// <summary>Shows probe results as they come and keeps them for the saved report.</summary>
internal sealed class ProbeReport(TextWriter console)
{
    private readonly StringBuilder text = new();

    public string Text => text.ToString();

    public void Line(string line = "")
    {
        console.WriteLine(line);
        text.AppendLine(line);
    }

    public void Heading(string heading)
    {
        Line();
        Line($"## {heading}");
    }
}
