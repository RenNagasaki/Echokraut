using System;
using System.Collections.Generic;
using System.IO;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// The game-voice stage changes game-voice characters through <see cref="IGameVoiceCharacterService"/>, which writes
/// <c>game_voice_character_edits.json</c>. Before its first edit the file's bytes (or its absence) go into
/// <see cref="E2eState.Marks"/>; afterwards, also after a failure, a cancel or (through <c>CleanupStage</c>) a crash,
/// the file is written back byte for byte and the service reloads it. Never <c>ResetToBase</c>: that would also drop
/// deltas the user had before the run.
/// </summary>
public static class E2eGameVoiceEdits
{
    /// <summary>Mark holding the snapshot: <see cref="Absent"/> or <c>base64:</c> + the file's bytes.</summary>
    internal const string BackupMark = "game-voice-edits-backup";

    internal const string Absent = "absent";
    private const string BytesPrefix = "base64:";

    /// <summary><c>&lt;plugin config dir&gt;/game_voice_character_edits.json</c>.</summary>
    public static string PathIn(string pluginConfigDir) => Path.Combine(pluginConfigDir, GameVoiceCharacterService.EditsFile);

    /// <summary>
    /// Records the file once and saves the state. A mark that is already there (a run that unloaded before it put the
    /// file back) is kept: it holds the original.
    /// </summary>
    public static void Snapshot(E2eContext ctx, string path)
    {
        if (ctx.State.Marks.ContainsKey(BackupMark)) return;
        ctx.State.Marks[BackupMark] = File.Exists(path) ? BytesPrefix + Convert.ToBase64String(File.ReadAllBytes(path)) : Absent;
        ctx.Save();
    }

    /// <summary>
    /// Writes the snapshot back (or deletes the file when there was none) and reloads <paramref name="characters"/>.
    /// <paramref name="keepMark"/> keeps the snapshot for the next part. False when there is no snapshot.
    /// </summary>
    public static bool Restore(E2eState state, string path, IGameVoiceCharacterService characters, bool keepMark = false)
    {
        if (state.Marks.GetValueOrDefault(BackupMark) is not { } snapshot) return false;
        if (snapshot == Absent)
        {
            if (File.Exists(path)) File.Delete(path);
        }
        else if (snapshot.StartsWith(BytesPrefix, StringComparison.Ordinal))
        {
            var bytes = Convert.FromBase64String(snapshot[BytesPrefix.Length..]);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = path + ".e2e-restore";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        else throw new InvalidDataException($"Mark {BackupMark} is neither '{Absent}' nor '{BytesPrefix}...'.");

        characters.ReloadEdits();
        if (!keepMark) state.Marks.Remove(BackupMark);
        return true;
    }
}
