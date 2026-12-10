namespace Echokraut.ReleaseTool.Output;

internal interface IToolOutput
{
    void Line(string text);

    void Warning(string text);

    void Error(string text);
}
