namespace Echokraut.ReleaseTool.Output;

internal sealed class ToolOutput(TextWriter stdout, TextWriter stderr) : IToolOutput
{
    public void Line(string text) => stdout.Write(text + "\n");

    public void Warning(string text) => stderr.Write("warning: " + OneLine(text) + "\n");

    public void Error(string text) => stderr.Write("error: " + OneLine(text) + "\n");

    private static string OneLine(string text) =>
        text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');
}
