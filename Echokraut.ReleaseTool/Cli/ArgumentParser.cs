namespace Echokraut.ReleaseTool.Cli;

internal static class ArgumentParser
{
    public const string Usage =
        "usage: Echokraut.ReleaseTool <check-inputs|github-release|pluginmaster-beta|pluginmaster-promote> [--option value ...]";

    private static readonly HashSet<string> FlagNames = new(StringComparer.Ordinal) { "dry-run", "print-download-url" };

    public static CommandArguments Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
            throw new ReleaseToolException(Usage);

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
                throw new ReleaseToolException($"{args[0]}: unexpected argument '{arg}'");

            var name = arg[2..];
            if (FlagNames.Contains(name))
            {
                if (!flags.Add(name))
                    throw new ReleaseToolException($"{args[0]}: --{name} given twice");
                continue;
            }

            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ReleaseToolException($"{args[0]}: option --{name} needs a value");
            if (!options.TryAdd(name, args[++i]))
                throw new ReleaseToolException($"{args[0]}: --{name} given twice");
        }

        return new CommandArguments(args[0], options, flags);
    }
}
