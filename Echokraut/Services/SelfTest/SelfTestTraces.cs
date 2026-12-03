using System.Linq;

namespace Echokraut.Services.SelfTest;

/// <summary>Removes what a self-test line or an E2E part left in the database (throwaway characters and their clip rows).</summary>
internal static class SelfTestTraces
{
    /// <summary>
    /// Deletes <paramref name="speaker"/>'s voice clip rows and the character itself — only when its name is
    /// <paramref name="expectedName"/>, so a real character is never touched.
    /// </summary>
    public static void RemoveCharacter(IDatabaseService db, INpcDataService npcData, DataClasses.NpcMapData? speaker,
        string expectedName)
    {
        if (speaker == null || speaker.Name != expectedName) return;
        var character = db.FindCharacter(speaker.Name, speaker.Gender, speaker.Race, (int)speaker.Language);
        if (character != null)
            foreach (var clip in db.GetVoiceClipsForCharacter(character.Id))
                db.DeleteVoiceClip(clip.Id);
        npcData.RemoveCharacter(speaker);
    }

    /// <summary>Removes every character called <paramref name="name"/> (cache + DB) with its clip rows; returns how many there were.</summary>
    public static int RemoveCharactersNamed(IDatabaseService db, INpcDataService npcData, string name)
    {
        var rows = CharactersNamed(db, name);
        foreach (var row in rows)
            foreach (var clip in db.GetVoiceClipsForCharacter(row.Id, 100000))
                db.DeleteVoiceClip(clip.Id);

        // Through the NPC data service so the in-memory cache loses them too (no ghost entry in the UI).
        foreach (var cached in npcData.MappedNpcs.Concat(npcData.MappedPlayers).Where(n => n.Name == name).ToList())
            npcData.RemoveCharacter(cached);
        foreach (var row in CharactersNamed(db, name))
            db.DeleteCharacter(row.Id);
        return rows.Count;
    }

    public static System.Collections.Generic.List<DataClasses.Database.CharacterEntity> CharactersNamed(IDatabaseService db, string name) =>
        db.GetAllCharacters().Where(c => c.Name == name).ToList();
}
