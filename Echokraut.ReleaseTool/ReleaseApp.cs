using Echokraut.ReleaseTool.Cli;
using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.Output;

namespace Echokraut.ReleaseTool;

internal sealed class ReleaseApp(IEnumerable<ICommand> commands, IToolOutput output)
{
    private readonly Dictionary<string, ICommand> _commands = commands.ToDictionary(c => c.Name, StringComparer.Ordinal);

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        try
        {
            var arguments = ArgumentParser.Parse(args);
            if (!_commands.TryGetValue(arguments.Command, out var command))
                throw new ReleaseToolException($"unknown command '{arguments.Command}'; {ArgumentParser.Usage}");
            arguments.EnsureOnly(command.Options);
            return await command.RunAsync(arguments, cancellationToken);
        }
        catch (ReleaseToolException e)
        {
            output.Error(e.Message);
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            output.Error(e.Message);
            return 1;
        }
    }
}
