using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Echokraut.DataClasses;
using Echokraut.DataClasses.Database;
using Echokraut.Enums;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Throwaway data for the lists with 100+ rows (stage <c>ui</c>, part <c>lists</c>, plan docs/plans/ingame-e2e.md › C1):
/// <see cref="Characters"/> NPCs named <c>Echokraut Selftest NNN</c> with one clip each (quest types spread over the
/// VCM filter), <see cref="DetailClips"/> clips on the first one (detail window) and <see cref="Phonetics"/> phonetic
/// corrections. Every name is in <see cref="E2eState.CreatedIds"/> before it is written, so a crash leaves nothing
/// <c>cleanup</c> cannot find. Only on an E2E config.
/// </summary>
public sealed class E2eListSeed(IDatabaseService db, INpcDataService npcData, IBackendService backend)
{
    public const int Characters = 120;
    public const int DetailClips = 110;
    public const int Phonetics = 110;
    public const string PhoneticPrefix = "EkE2Elist";

    /// <summary>Quest types the seeded clips cycle through (the VCM quest-type filter must split them).</summary>
    internal static readonly QuestType[] SeedTypes = [QuestType.MSQ, QuestType.SideQuest, QuestType.None];

    public static string CharacterName(int index) => $"{PipelineCheck.SpeakerName} {index:000}";
    public static string PhoneticOriginal(int index) => $"{PhoneticPrefix}{index:000}";
    public static string ClipText(string characterName, int clip) =>
        $"{characterName} line {clip.ToString("000", System.Globalization.CultureInfo.InvariantCulture)}.";

    /// <summary>How many seeded characters carry <paramref name="type"/> (one clip each, the first one all detail clips too).</summary>
    public static int CharactersOfType(QuestType type) =>
        Enumerable.Range(1, Characters).Count(i => SeedTypes[(i - 1) % SeedTypes.Length] == type);

    public void Seed(E2eContext ctx, ClientLanguage language, string voiceKey)
    {
        for (var i = 1; i <= Phonetics; i++)
        {
            var original = PhoneticOriginal(i);
            ctx.State.CreatedIds.Add(CleanupStage.PhoneticPrefix + original);
        }
        for (var i = 1; i <= Characters; i++) ctx.State.CreatedIds.Add(CleanupStage.CharacterPrefix + CharacterName(i));
        ctx.Save();

        for (var i = 1; i <= Phonetics; i++) npcData.UpsertPhoneticCorrection(PhoneticOriginal(i), PhoneticOriginal(i) + "x");

        var eventId = new EKEventId(0, TextSource.AddonTalk);
        for (var i = 1; i <= Characters; i++)
        {
            var name = CharacterName(i);
            npcData.GetAddCharacterMapData(new NpcMapData(ObjectKind.EventNpc)
            {
                Name = name,
                Race = NpcRaces.Hyur,
                Gender = Genders.Male,
                Language = language,
            }, eventId, backend);
            var character = db.FindCharacter(name, Genders.Male, NpcRaces.Hyur, (int)language)
                            ?? throw new InvalidOperationException($"{name} not in the database after adding it");
            var clips = i == 1 ? DetailClips : 1;
            for (var c = 1; c <= clips; c++)
            {
                var text = ClipText(name, c);
                db.LogOrUpdateVoiceClip(new VoiceClipEntity
                {
                    CharacterId = character.Id,
                    Language = (int)language,
                    TextSource = (int)TextSource.AddonTalk,
                    VoiceKey = voiceKey,
                    OriginalText = text,
                    CleanedText = text,
                    BodyType = (int)BodyType.Adult,
                    QuestType = (int)SeedTypes[(i - 1) % SeedTypes.Length],
                });
            }
        }
    }

    /// <summary>Removes what <see cref="Seed"/> wrote (characters with their clips, phonetics) and their ids; returns what is left.</summary>
    public IReadOnlyList<string> Remove(E2eContext ctx)
    {
        var left = new List<string>();
        for (var i = 1; i <= Phonetics; i++)
        {
            npcData.DeletePhoneticCorrection(PhoneticOriginal(i));
            ctx.State.CreatedIds.Remove(CleanupStage.PhoneticPrefix + PhoneticOriginal(i));
        }
        if (npcData.GetPhoneticCorrections().Any(p => p.OriginalText.StartsWith(PhoneticPrefix, StringComparison.Ordinal)))
            left.Add("phonetic corrections");
        for (var i = 1; i <= Characters; i++)
        {
            var name = CharacterName(i);
            if (SelfTestTraces.RemoveCharactersNamed(db, npcData, name) >= 0 && SelfTestTraces.CharactersNamed(db, name).Count == 0)
                ctx.State.CreatedIds.Remove(CleanupStage.CharacterPrefix + name);
            else left.Add(name);
        }
        ctx.Save();
        return left;
    }
}
