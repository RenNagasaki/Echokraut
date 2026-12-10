namespace Echokraut.ReleaseTool.Cli;

internal sealed class CommandArguments(
    string command,
    IReadOnlyDictionary<string, string> options,
    IReadOnlySet<string> flags)
{
    public string Command { get; } = command;

    public string Required(string name) =>
        options.TryGetValue(name, out var value)
            ? value
            : throw new ReleaseToolException($"{Command}: option --{name} is required");

    public string? Optional(string name) => options.TryGetValue(name, out var value) ? value : null;

    public bool HasFlag(string name) => flags.Contains(name);

    public void EnsureOnly(IReadOnlyCollection<string> allowed)
    {
        foreach (var name in options.Keys.Concat(flags))
        {
            if (!allowed.Contains(name))
                throw new ReleaseToolException($"{Command}: unknown option --{name}");
        }
    }
}
