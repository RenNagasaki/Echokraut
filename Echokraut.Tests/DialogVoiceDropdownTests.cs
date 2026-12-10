using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class DialogVoiceDropdownTests
{
    private static NpcMapData Speaker(string name = "Alisaie", string voice = "Female_Elezen_NPC010.wav", Genders gender = Genders.Female) =>
        new(ObjectKind.EventNpc) { Name = name, Gender = gender, Race = NpcRaces.Elezen, RaceStr = "Elezen", voice = voice };

    private static EchokrautVoice Voice(string key, Genders gender, NpcRaces race, bool isDefault = false) => new()
    {
        BackendVoice = key,
        VoiceName = System.IO.Path.GetFileNameWithoutExtension(key),
        AllowedGenders = [gender],
        AllowedRaces = [race],
        IsDefault = isDefault,
    };

    [Fact]
    public void For_SameSpeakerRevisionAndVoice_IsEqual()
    {
        Assert.Equal(DialogVoiceDropdown.For(Speaker(), 3), DialogVoiceDropdown.For(Speaker(), 3));
    }

    [Fact]
    public void For_AssignedVoiceDiffersOnlyInCase_IsEqual()
    {
        Assert.Equal(DialogVoiceDropdown.For(Speaker(voice: "female_elezen_npc010.WAV"), 3), DialogVoiceDropdown.For(Speaker(), 3));
    }

    [Fact]
    public void For_OtherSpeaker_Differs()
    {
        Assert.NotEqual(DialogVoiceDropdown.For(Speaker(name: "Alphinaud"), 3), DialogVoiceDropdown.For(Speaker(), 3));
    }

    [Fact]
    public void For_OtherVoicesRevision_Differs()
    {
        Assert.NotEqual(DialogVoiceDropdown.For(Speaker(), 4), DialogVoiceDropdown.For(Speaker(), 3));
    }

    [Fact]
    public void For_OtherAssignedVoice_Differs()
    {
        Assert.NotEqual(DialogVoiceDropdown.For(Speaker(voice: "Female_Elezen_NPC011.wav"), 3), DialogVoiceDropdown.For(Speaker(), 3));
    }

    [Fact]
    public void For_SameSpeakerWithOtherGender_Differs()
    {
        Assert.NotEqual(DialogVoiceDropdown.For(Speaker(gender: Genders.Male), 3), DialogVoiceDropdown.For(Speaker(), 3));
    }

    [Fact]
    public void Build_OffersOnlySelectableVoices_InListOrder()
    {
        var all = new List<EchokrautVoice>
        {
            Voice("Male_Hyur_NPC001.wav", Genders.Male, NpcRaces.Hyur),
            Voice("Female_Elezen_NPC010.wav", Genders.Female, NpcRaces.Elezen),
            Voice("Narrator.wav", Genders.Male, NpcRaces.Hyur, isDefault: true),
            Voice("Female_Elezen_NPC011.wav", Genders.Female, NpcRaces.Elezen),
        };

        var model = DialogVoiceDropdown.Build(Speaker(), all);

        Assert.Equal(["Female_Elezen_NPC010.wav", "Narrator.wav", "Female_Elezen_NPC011.wav"], model.Voices.Select(v => v.BackendVoice));
        Assert.Equal(["NPC010", "Narrator", "NPC011"], model.Labels);
        Assert.Equal("NPC010", model.Selected);
    }

    [Fact]
    public void Build_AssignedVoiceFilteredOut_IsOfferedAtTheEndAndSelected()
    {
        var all = new List<EchokrautVoice>
        {
            Voice("Male_Hyur_NPC001.wav", Genders.Male, NpcRaces.Hyur),
            Voice("Female_Elezen_NPC010.wav", Genders.Female, NpcRaces.Elezen),
        };

        var model = DialogVoiceDropdown.Build(Speaker(voice: "male_hyur_npc001.wav"), all);

        Assert.Equal(["Female_Elezen_NPC010.wav", "Male_Hyur_NPC001.wav"], model.Voices.Select(v => v.BackendVoice));
        Assert.Equal("NPC001", model.Selected);
    }

    [Fact]
    public void Build_AssignedVoiceNotInTheList_SelectsNothing()
    {
        var all = new List<EchokrautVoice> { Voice("Female_Elezen_NPC010.wav", Genders.Female, NpcRaces.Elezen) };

        var model = DialogVoiceDropdown.Build(Speaker(voice: "Gone.wav"), all);

        Assert.Equal(["Female_Elezen_NPC010.wav"], model.Voices.Select(v => v.BackendVoice));
        Assert.Equal(string.Empty, model.Selected);
    }

    [Fact]
    public void Build_NoAssignedVoice_SelectsNothing()
    {
        var all = new List<EchokrautVoice> { Voice("Female_Elezen_NPC010.wav", Genders.Female, NpcRaces.Elezen) };

        var model = DialogVoiceDropdown.Build(Speaker(voice: ""), all);

        Assert.Single(model.Voices);
        Assert.Equal(string.Empty, model.Selected);
    }

    [Fact]
    public void Build_TwoVoicesWithTheSameDisplayName_SelectsByKey()
    {
        var all = new List<EchokrautVoice>
        {
            Voice("Female_Elezen_NPC010.wav", Genders.Female, NpcRaces.Elezen),
            Voice("Female_Elezen-Elder_NPC010.wav", Genders.Female, NpcRaces.Elezen),
        };

        var model = DialogVoiceDropdown.Build(Speaker(voice: "Female_Elezen-Elder_NPC010.wav"), all);

        Assert.Equal(["NPC010 (Female_Elezen_NPC010)", "NPC010 (Female_Elezen-Elder_NPC010)"], model.Labels);
        Assert.Equal("NPC010 (Female_Elezen-Elder_NPC010)", model.Selected);
    }
}
