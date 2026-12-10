using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Echokraut.Helper.Functional;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Production side of the <c>alltalk-switch</c> process seam: what of a stub AllTalk is still alive, read from one
/// <see cref="ISystemProcessTable"/> snapshot. The table reads command lines only for uv/python, so the stub's
/// python is found by the stub folder in its command line, its <c>cmd.exe</c> by its installer parent, and the
/// installer by its image under <c>EchokrautLocalInstaller</c>. The scenario judges while no EchokrauTTS runs,
/// so every installer process under the root is a leftover of the AllTalk start.
/// </summary>
public static class E2eAllTalkProcessCounter
{
    public static Func<string, E2eAllTalkProcesses> For(ISystemProcessTable table, Func<string> installRoot) =>
        stubFolder => Count(table.Snapshot(), stubFolder, Path.Join(installRoot(), LocalInstallerProvisioner.InstallerFolderName));

    internal static E2eAllTalkProcesses Count(IReadOnlyList<SystemProcess> processes, string stubFolder, string installerFolder)
    {
        var installers = processes.Where(p => IsUnder(p.ImagePath, installerFolder)).Select(p => p.Id).ToHashSet();
        var stub = processes.Count(p =>
            (p.CommandLine?.Contains(stubFolder, StringComparison.OrdinalIgnoreCase) ?? false)
            || (installers.Contains(p.ParentId) && IsCmd(p.ImagePath)));
        return new E2eAllTalkProcesses(stub, installers.Count);
    }

    private static bool IsUnder(string? path, string folder)
    {
        if (path == null) return false;
        var root = folder.TrimEnd('\\', '/');
        return path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCmd(string? imagePath) =>
        imagePath != null && string.Equals(Path.GetFileName(imagePath.Replace('\\', '/')), "cmd.exe", StringComparison.OrdinalIgnoreCase);
}
