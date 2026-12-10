using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>
/// Resolution steps 2-4 of a live speaker onto a game-voice character: by npc id, else by name, else
/// by context name. Several characters or a conflicting item at a step end the resolution with
/// <see cref="GameVoiceResolutionSource.Conflict"/>; later steps are not tried. Step 1 (collecting the
/// ids) and step 5 (automatic ownership) belong to the reference service.
/// </summary>
public static class GameVoiceCharacterResolver
{
    /// <summary>Code used by context names and splits (<c>DE|EN|FR|JA</c>).</summary>
    public static string LanguageCode(ClientLanguage language) => language switch
    {
        ClientLanguage.German => "DE",
        ClientLanguage.French => "FR",
        ClientLanguage.Japanese => "JA",
        _ => "EN",
    };

    /// <param name="speakerName">Live speaker name in the client language.</param>
    /// <param name="ids">ENpcResident ids collected in step 1.</param>
    /// <param name="englishNames">English names of <paramref name="ids"/>.</param>
    /// <param name="context">Story context of the line; evaluated only when a context name could match.</param>
    /// <param name="isReached">(boundary token, patch key) -> reached, as <c>IStoryProgressService.IsReached</c>.</param>
    public static GameVoiceCharacterMatch Resolve(GameVoiceCharacterSet set, string? speakerName, ClientLanguage language,
        IReadOnlyCollection<uint> ids, IReadOnlyCollection<string> englishNames, Lazy<StoryContext?> context,
        Func<string, string, bool> isReached)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(englishNames);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(isReached);

        var byId = Decide(ids.Where(i => i != 0).Distinct().SelectMany(set.ByNpcId).Select(h => (h.Character, h.Conflicted)),
            GameVoiceResolutionSource.NpcId);
        if (byId != null) return byId;

        var names = new[] { speakerName ?? "" }.Concat(englishNames)
            .Select(n => VoiceExtractKey.Normalize(n ?? ""))
            .Where(n => n.Length > 0)
            .Distinct()
            .ToList();

        var byName = Decide(names.Where(n => !set.IsGenericName(n)).SelectMany(set.ByName).Select(h => (h.Character, h.Conflicted)),
            GameVoiceResolutionSource.Name);
        if (byName != null) return byName;

        var code = LanguageCode(language);
        var entries = names.SelectMany(n => set.ContextNamesFor(n, code)).Distinct().ToList();
        if (entries.Count == 0) return GameVoiceCharacterMatch.None;
        var ctx = context.Value;
        var byContext = Decide(entries.Where(e => ContextMatches(e.ContextName, ctx, isReached)).Select(e => (e.Character, e.Conflicted)),
            GameVoiceResolutionSource.ContextName);
        return byContext ?? GameVoiceCharacterMatch.None;
    }

    /// <summary>
    /// (questIds empty OR the line's quest is listed and came from <c>LineQuest</c>/<c>LineQuestNotAccepted</c>)
    /// AND (fromPatch empty OR reached) AND (toPatch empty OR not reached). No context = no match;
    /// <c>PatchKey ""</c> never satisfies a <c>fromPatch</c>.
    /// </summary>
    public static bool ContextMatches(GameVoiceCharacterContextName contextName, StoryContext? context, Func<string, string, bool> isReached)
    {
        ArgumentNullException.ThrowIfNull(contextName);
        ArgumentNullException.ThrowIfNull(isReached);
        if (context == null || !contextName.HasCondition) return false;

        if (contextName.QuestIds.Count > 0)
        {
            var fromLine = context.Source is StoryContextSource.LineQuest or StoryContextSource.LineQuestNotAccepted;
            if (!fromLine || !contextName.QuestIds.Contains(context.QuestId)) return false;
        }
        if (contextName.FromPatch.Length > 0 && (context.PatchKey.Length == 0 || !isReached(contextName.FromPatch, context.PatchKey)))
            return false;
        if (contextName.ToPatch.Length > 0 && context.PatchKey.Length > 0 && isReached(contextName.ToPatch, context.PatchKey))
            return false;
        return true;
    }

    private static GameVoiceCharacterMatch? Decide(IEnumerable<(GameVoiceCharacter Character, bool Conflicted)> hits, GameVoiceResolutionSource source)
    {
        var list = hits.ToList();
        if (list.Count == 0) return null;
        if (list.Any(h => h.Conflicted) || list.Select(h => h.Character.Id).Distinct().Count() > 1)
            return GameVoiceCharacterMatch.Conflict;
        var character = list[0].Character;
        return character.Disabled
            ? new GameVoiceCharacterMatch(character.Id, GameVoiceResolutionSource.Disabled)
            : new GameVoiceCharacterMatch(character.Id, source);
    }
}
