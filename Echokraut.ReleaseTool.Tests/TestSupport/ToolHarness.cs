using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.Output;

namespace Echokraut.ReleaseTool.Tests.TestSupport;

internal sealed class ToolHarness
{
    private readonly StringWriter _stdout = new();
    private readonly StringWriter _stderr = new();

    public ToolHarness()
    {
        Output = new ToolOutput(_stdout, _stderr);
    }

    public IToolOutput Output { get; }

    public string Stdout => _stdout.ToString();

    public string Stderr => _stderr.ToString();

    public Task<int> RunAsync(ICommand command, params string[] args) =>
        new ReleaseApp([command], Output).RunAsync(args, CancellationToken.None);
}
