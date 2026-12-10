using System;
using System.IO;
using System.Linq;
using System.Text;
using Echokraut.Helper.Functional;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// What is left of the AllTalk stub after a switch away from it: processes whose command line names the stub
/// folder, and <c>EchokrautLocalInstaller</c> processes started in mode <c>start</c>. Counted by the production
/// seam of <see cref="Scenarios.AllTalkSwitchScenario"/> for the stub folder it is given.
/// </summary>
public sealed record E2eAllTalkProcesses(int StubProcesses, int StartInstallers);

/// <summary>
/// A fake local AllTalk under <c>&lt;installRoot&gt;\alltalk_tts\</c> for the E2E scenario <c>alltalk-switch</c>.
/// The installer's <c>start</c> mode feeds <c>cmd.exe</c> the conda activation and <c>python -u script.py</c>
/// and writes <c>Ready.txt</c> on <c>Server Ready</c>; the stub's <c>conda.bat</c> only puts the EchokrauTTS
/// venv python on <c>PATH</c>, and its <c>script.py</c> answers <c>GET /api/ready</c> alone. Written and removed
/// only with <see cref="MarkerFile"/>, so a real AllTalk install is never touched.
/// </summary>
public static class E2eAllTalkStub
{
    public const string MarkerFile = "EkE2E.marker";
    public const string CreatedId = "dir:alltalk-stub";

    public enum Removal { Absent, Removed, RefusedNoMarker }

    public static string Folder(string installRoot) => TtsPaths.AllTalkRoot(installRoot);

    public static string ReadyFile(string installRoot) =>
        Path.Join(installRoot, LocalInstallerProvisioner.InstallerFolderName, "Ready.txt");

    /// <summary>The loopback port of <paramref name="baseUrl"/>, else why the stub cannot run there.</summary>
    public static (int Port, string? Blocker) Check(string installRoot, string baseUrl)
    {
        if (installRoot.Contains(' '))
            return (0, $"the install root '{installRoot}' contains a space (the installer starts 'python -u <path>' unquoted)");
        if (installRoot.Any(c => c > 127))
            return (0, $"the install root '{installRoot}' is not ASCII (cmd reads the stub's conda.bat in the OEM code page)");
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || !uri.IsLoopback)
            return (0, $"AllTalk URL '{baseUrl}' is not loopback");
        return (uri.Port, null);
    }

    /// <summary>The <c>Scripts</c> folder of the first <c>echokrautts\.venv*</c> (ordinal order) that holds a <c>python.exe</c>.</summary>
    public static string? FindPython(string installRoot)
    {
        var root = TtsPaths.EchokrauTtsRoot(installRoot);
        if (!Directory.Exists(root)) return null;
        return Directory.GetDirectories(root, ".venv*")
            .OrderBy(d => d, StringComparer.Ordinal)
            .Select(d => Path.Join(d, "Scripts"))
            .FirstOrDefault(s => File.Exists(Path.Join(s, "python.exe")));
    }

    /// <summary>Writes the stub; null when written, else why it was refused (a folder without the marker).</summary>
    public static string? Write(string installRoot, int port, string pythonDir)
    {
        if (Refusal(installRoot) is { } refused) return refused;
        var folder = Folder(installRoot);
        var marker = Path.Join(folder, MarkerFile);
        Directory.CreateDirectory(folder);
        File.WriteAllText(marker, "E2E AllTalk stub, removed by the E2E run.");
        var environment = Path.Join(folder, "alltalk_environment");
        var condabin = Path.Join(environment, "conda", "condabin");
        Directory.CreateDirectory(condabin);
        Directory.CreateDirectory(Path.Join(environment, "env"));
        File.WriteAllText(Path.Join(condabin, "conda.bat"), CondaBat(pythonDir), Encoding.ASCII);
        File.WriteAllText(Path.Join(folder, "script.py"), Script(port), new UTF8Encoding(false));
        return null;
    }

    /// <summary>Why the stub may not be written: an AllTalk folder without the marker; null when it may.</summary>
    public static string? Refusal(string installRoot)
    {
        var folder = Folder(installRoot);
        return Directory.Exists(folder) && !File.Exists(Path.Join(folder, MarkerFile))
            ? $"{folder} exists without {MarkerFile} (a real AllTalk install?), not touched"
            : null;
    }

    public static string CondaBat(string pythonDir) => $"@echo off\r\nset \"PATH={pythonDir};%PATH%\"\r\n";

    /// <summary>
    /// stdlib server on 127.0.0.1:<paramref name="port"/>. Only <c>/api/ready</c> answers 200: a 200 empty
    /// <c>/api/voices</c> would make <c>BackendService.MapVoices</c> delete every voice row.
    /// </summary>
    public static string Script(int port) => $$"""
        import http.server


        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                if self.path == "/api/ready":
                    body = b"Ready"
                    self.send_response(200)
                    self.send_header("Content-Type", "text/plain")
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                else:
                    self.send_error(404)

            def do_POST(self):
                self.send_error(404)

            def log_message(self, format, *args):
                pass


        server = http.server.ThreadingHTTPServer(("127.0.0.1", {{port}}), Handler)
        print("Server Ready", flush=True)
        server.serve_forever()

        """;

    /// <summary>Deletes the stub folder, only when it carries the marker.</summary>
    public static Removal Remove(string installRoot)
    {
        var folder = Folder(installRoot);
        if (!Directory.Exists(folder)) return Removal.Absent;
        if (!File.Exists(Path.Join(folder, MarkerFile))) return Removal.RefusedNoMarker;
        Directory.Delete(folder, true);
        return Removal.Removed;
    }

    /// <summary>Deletes a <c>Ready.txt</c> next to the installer; a stale one makes <c>StartInstance</c> report ready at once.</summary>
    public static bool RemoveReadyFile(string installRoot)
    {
        var ready = ReadyFile(installRoot);
        if (!File.Exists(ready)) return false;
        File.Delete(ready);
        return true;
    }
}
