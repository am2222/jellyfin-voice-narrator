using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Narration;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class VoiceChoiceTests
{
    private static Mood M(string name) => Mood.All.Single(m => m.Name == name);

    [Theory]
    [InlineData("scary", false)]
    [InlineData("action", false)]
    [InlineData("dramatic", false)]
    [InlineData("happy", true)]
    [InlineData("romantic", true)]
    public void MatchTheMood_PicksByMood(string mood, bool female)
        => Assert.Equal(female, M(mood).IsFemale(new PluginConfiguration()));

    [Fact]
    public void AlwaysAMan_UsesMaleVoicesEverywhere()
    {
        var c = new PluginConfiguration { NarratorVoice = "male" };
        foreach (var m in Mood.All)
        {
            Assert.Equal(m.Male, m.Voices(c));
            Assert.Equal(c.ElevenLabsVoiceId, m.ElevenLabsVoice(c));
        }
    }

    [Fact]
    public void AlwaysAWoman_UsesFemaleVoicesEverywhere()
    {
        var c = new PluginConfiguration { NarratorVoice = "female" };
        foreach (var m in Mood.All)
        {
            Assert.Equal(m.Female, m.Voices(c));
            Assert.Equal(c.ElevenLabsFemaleVoiceId, m.ElevenLabsVoice(c));
        }
    }
}
