using Echokraut.ReleaseTool.Cli;

namespace Echokraut.ReleaseTool.Commands;

internal interface ICommand
{
    string Name { get; }

    IReadOnlyCollection<string> Options { get; }

    Task<int> RunAsync(CommandArguments arguments, CancellationToken cancellationToken);
}
