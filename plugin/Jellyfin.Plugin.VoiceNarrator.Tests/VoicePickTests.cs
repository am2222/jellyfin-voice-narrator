using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Narration;
using Jellyfin.Plugin.VoiceNarrator.Tts;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class VoicePickTests
{
    private static Mood M(string name) => Mood.All.Single(m => m.Name == name);

    [Fact]
    public void PickedVoices_ReplaceTheMoodVoices()
    {
        var c = new PluginConfiguration { NarratorVoice = "female", GeminiFemaleVoice = "Sulafat", TypecastFemaleVoice = "tc_x" };
        var v = M("scary").Voices(c);
        Assert.Equal("Sulafat", v.Gemini);
        Assert.Equal("tc_x", v.Typecast);
        Assert.Equal(M("scary").Female.OpenAi, v.OpenAi); // not picked: still the mood's voice
    }

    [Fact]
    public void PickedVoice_OnlyAppliesToItsGender()
    {
        var c = new PluginConfiguration { NarratorVoice = "male", GeminiFemaleVoice = "Sulafat" };
        Assert.Equal(M("action").Male.Gemini, M("action").Voices(c).Gemini);
    }

    [Fact]
    public void VoiceKey_UnchangedWhenNothingPicked()
    {
        // Same key as before voices could be picked, so upgrading doesn't re-voice every title.
        Assert.Equal("male", M("action").VoiceKey(new PluginConfiguration()));
        Assert.Equal("female", M("happy").VoiceKey(new PluginConfiguration()));
    }

    [Fact]
    public void VoiceKey_ChangesWhenAVoiceIsPicked()
    {
        Assert.NotEqual("male", M("action").VoiceKey(new PluginConfiguration { GeminiMaleVoice = "Algenib" }));
        Assert.NotEqual("male", M("action").VoiceKey(new PluginConfiguration { ElevenLabsVoiceId = "someone-else" }));
    }

    [Fact]
    public void ParseTypecast_KeepsVoicesForThePluginsModel()
    {
        const string json = """
            [{"voice_id":"tc_a","voice_name":{"eng":"Ozzie"},"gender":"male","age":"middle_age","use_cases":["Audiobook/Storytelling"],
              "models":[{"version":"ssfm-v31","emotions":["normal"]}]},
             {"voice_id":"tc_b","voice_name":{"eng":"Old"},"gender":"female","models":[{"version":"ssfm-v21","emotions":["normal"]}]}]
            """;
        var v = Assert.Single(VoiceCatalog.ParseTypecast(json));
        Assert.Equal(new VoiceOption("tc_a", "Ozzie", "male", "middle age, Audiobook/Storytelling"), v);
    }

    [Fact]
    public void ParseElevenLabs_SplitsNameAndDescription()
    {
        const string json = """
            {"voices":[{"voice_id":"pF","name":"Lily - Velvety Actress","labels":{"gender":"female","age":"middle_aged"}},
                       {"voice_id":"zz","name":"My Clone","labels":{}}]}
            """;
        var list = VoiceCatalog.ParseElevenLabs(json);
        Assert.Equal(new VoiceOption("pF", "Lily", "female", "Velvety Actress"), list[0]);
        Assert.Equal(new VoiceOption("zz", "My Clone", "neutral", string.Empty), list[1]);
    }

    [Fact]
    public void MoodDefaults_AreInTheVoiceLists()
    {
        foreach (var m in Mood.All)
        {
            Assert.Contains(VoiceCatalog.Gemini, v => v.Id == m.Male.Gemini && v.Gender == "male");
            Assert.Contains(VoiceCatalog.Gemini, v => v.Id == m.Female.Gemini && v.Gender == "female");
            Assert.Contains(VoiceCatalog.OpenAi, v => v.Id == m.Male.OpenAi);
            Assert.Contains(VoiceCatalog.OpenAi, v => v.Id == m.Female.OpenAi);
        }
    }
}
